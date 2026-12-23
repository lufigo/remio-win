using System.Text.Json;
using Remio.Core.Net;
using Remio.Core.Store;

namespace Remio.Core.Sync;

public enum SyncStatus { Idle, Syncing, Offline, AuthRequired, Failed }

public sealed record SyncState(SyncStatus Status, string? Code = null);

/// Offline-first sync (SYNC.md, D-014): local edits land in the records at once and wait in the outbox;
/// SyncAsync pushes the outbox and pulls from the cursor until has_more is false. A port of the Apple SyncEngine.
public sealed class SyncEngine
{
    private const int Batch = 200; // the server takes 500 changes and 1 MB

    private readonly LocalDatabase _db;
    private readonly ISyncTransport _api;
    private readonly string _deviceId;
    private readonly HlcClock _clock;
    private readonly Lock _gate = new();
    private Task? _running;
    private bool _again;

    public SyncState State { get; private set; } = new(SyncStatus.Idle);
    public event Action<SyncState>? StateChanged;

    public SyncEngine(LocalDatabase db, ISyncTransport api, string deviceId, Func<long>? now = null)
    {
        _db = db;
        _api = api;
        _deviceId = deviceId;
        var time = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var parts = (db.GetMeta(LocalDatabase.Meta.Hlc) ?? "0.0").Split('.');
        var wall = long.TryParse(parts[0], out var w) ? w : 0;
        var counter = parts.Length > 1 && int.TryParse(parts[1], out var c) ? c : 0;
        // a clock once set far ahead must not drag every later edit past the server's 5 minute limit
        if (wall > time() + 5 * 60_000) { wall = time(); counter = 0; }
        var tag = db.GetMeta(LocalDatabase.Meta.HlcTag);
        if (tag is null)
        {
            tag = Guid.NewGuid().ToString("N")[..16];
            db.SetMeta(LocalDatabase.Meta.HlcTag, tag);
        }
        _clock = new HlcClock(tag, wall, counter, time);
    }

    /// Applies the edits locally and queues them; the network is not needed.
    public void Commit(params IReadOnlyList<Edit> edits)
    {
        if (edits.Count == 0) return;
        var changes = edits.Select(e =>
        {
            var hlc = _clock.Tick();
            return new Change
            {
                ChangeId = Uuid7.New(), Entity = e.Entity, Id = e.Id,
                ListId = Entities.InCalendar(e.Entity) ? null : e.ListId, CalendarId = Entities.InCalendar(e.Entity) ? e.ListId : null,
                Fields = (e.Fields ?? new Dictionary<string, object?>())
                    .ToDictionary(f => f.Key, f => new Field(JsonSerializer.SerializeToElement(f.Value), hlc)),
                Deleted = e.Delete ? hlc : null, Restored = e.Restore ? hlc : null,
            };
        }).ToList();
        _db.Commit(changes, ClockValue);
    }

    /// One sync at a time: a call during a running sync waits for it and asks for one more round.
    public Task SyncAsync()
    {
        lock (_gate)
        {
            if (_running is not null) { _again = true; return _running; }
            return _running = Task.Run(Rounds);
        }
    }

    private async Task Rounds()
    {
        while (true)
        {
            await Round();
            lock (_gate)
            {
                if (!_again) { _running = null; return; }
                _again = false;
            }
        }
    }

    private async Task Round()
    {
        if (State.Status != SyncStatus.Offline) Set(new(SyncStatus.Syncing)); // a retry stays "offline" until it works
        try
        {
            var rejected = await Push();
            await Pull();
            Set(rejected is null ? new(SyncStatus.Idle) : new(SyncStatus.Failed, rejected));
        }
        catch (ApiException e)
        {
            Set(e.Failure switch
            {
                ApiFailure.Network => new(SyncStatus.Offline),
                ApiFailure.SignedOut => new(SyncStatus.AuthRequired),
                _ => new(SyncStatus.Failed, e.Code),
            });
        }
        catch (Exception e) { Set(new(SyncStatus.Failed, e.GetType().Name)); } // never leave the state on syncing
    }

    /// Returns the code of the first change the server rejected, so the UI can say that an edit was dropped.
    private async Task<string?> Push()
    {
        string? first = null;
        while (true)
        {
            var batch = _db.Outbox(Batch);
            if (batch.Count == 0) return first;
            var res = await _api.PushAsync(_deviceId, batch);
            if (res.ServerHlc is { } h) _clock.Observe(h);
            var rejected = false;
            var drop = new List<(string, string)>();
            for (var i = 0; i < batch.Count; i++)
            {
                var r = i < res.Results.Count ? res.Results[i] : null;
                if (r?.Error?.Code == "duplicate" && batch[i].Entity == Entities.Completion)
                    drop.Add((batch[i].Entity, batch[i].Id)); // another device completed the same occurrence first
                else if (r?.Status == "rejected") { rejected = true; first ??= r.Error?.Code ?? "rejected"; }
            }
            _db.FinishPush(batch.Select(c => c.ChangeId), drop);
            if (rejected) _db.ResetForResync(); // rolls the optimistic edit back by reloading
        }
    }

    private async Task Pull()
    {
        // a module the app did not ask for before: its older records are behind the cursor
        if (_db.GetMeta(LocalDatabase.Meta.Modules) != Entities.Modules)
        {
            _db.SetMeta(LocalDatabase.Meta.Cursor, "0");
            _db.SetMeta(LocalDatabase.Meta.Modules, Entities.Modules);
        }
        var cursor = long.TryParse(_db.GetMeta(LocalDatabase.Meta.Cursor), out var c) ? c : 0;
        while (true)
        {
            PullResponse page;
            try { page = await _api.PullAsync(cursor); }
            catch (ApiException e) when (e.Status == 410 && cursor > 0) // cursor_expired: full resync (D-037)
            {
                _db.ResetForResync();
                cursor = 0;
                continue;
            }
            if (page.ServerHlc is { } h) _clock.Observe(h);
            _db.ApplyPage(page, ClockValue);
            cursor = page.NextCursor;
            if (!page.HasMore) return;
        }
    }

    private string ClockValue => $"{_clock.Wall}.{_clock.Counter}";

    private void Set(SyncState s)
    {
        if (s == State) return;
        State = s;
        StateChanged?.Invoke(s);
    }
}
