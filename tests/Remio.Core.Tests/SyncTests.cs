using Remio.Core.Net;
using Remio.Core.Store;
using Remio.Core.Sync;

namespace Remio.Core.Tests;

public sealed class SyncTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
    private readonly LocalDatabase _db;
    private readonly Fake _api = new();

    public SyncTests() => _db = new LocalDatabase(_file);

    public void Dispose()
    {
        _db.Dispose();
        foreach (var f in new[] { _file, _file + "-wal", _file + "-shm" }) File.Delete(f);
    }

    private SyncEngine Engine() => new(_db, _api, "device");

    private static Edit Title(string title, string id = "t1") =>
        new(Entities.Task, id, "l1", new Dictionary<string, object?> { ["title"] = title });

    [Fact]
    public async Task LocalEditIsVisibleAtOnceAndPushedLater()
    {
        var engine = Engine();
        engine.Commit(Title("Milk"));
        Assert.Equal("Milk", _db.Record(Entities.Task, "t1")!.Text("title"));
        Assert.Equal(1, _db.OutboxCount());
        await engine.SyncAsync();
        Assert.Equal(0, _db.OutboxCount());
        Assert.Single(_api.Pushed);
        Assert.Equal(SyncStatus.Idle, engine.State.Status);
    }

    [Fact]
    public async Task OlderPullDoesNotUndoNewerLocalEdit()
    {
        var engine = Engine();
        engine.Commit(Title("new"));
        var old = new Change { Entity = Entities.Task, Id = "t1", ListId = "l1", Fields = { ["title"] = new(System.Text.Json.JsonSerializer.SerializeToElement("old"), "1.0000.x") } }.AsRec();
        _api.Pages.Enqueue(new PullResponse { Records = [old], NextCursor = 5 });
        await engine.SyncAsync();
        Assert.Equal("new", _db.Record(Entities.Task, "t1")!.Text("title"));
        Assert.Equal("5", _db.GetMeta(LocalDatabase.Meta.Cursor));
    }

    [Fact]
    public async Task OfflineKeepsTheOutbox()
    {
        var engine = Engine();
        engine.Commit(Title("Milk"));
        _api.Offline = true;
        await engine.SyncAsync();
        Assert.Equal(SyncStatus.Offline, engine.State.Status);
        Assert.Equal(1, _db.OutboxCount());
    }

    [Fact]
    public async Task RemovedListTakesItsRecords()
    {
        var engine = Engine();
        engine.Commit(Title("Milk"));
        _api.Pages.Enqueue(new PullResponse { ListRemoved = [new("l1", 9)], NextCursor = 9 });
        await engine.SyncAsync();
        Assert.Empty(_db.Records());
    }

    [Fact]
    public async Task RejectedChangeIsRolledBack()
    {
        var engine = Engine();
        engine.Commit(Title("forbidden"));
        _api.Reject = "forbidden";
        await engine.SyncAsync();
        Assert.Equal(new SyncState(SyncStatus.Failed, "forbidden"), engine.State);
        Assert.Empty(_db.Records());
    }

    [Fact]
    public async Task DeleteThenRestore()
    {
        var engine = Engine();
        engine.Commit(Title("Milk"));
        engine.Commit(new Edit(Entities.Task, "t1", "l1", Delete: true));
        Assert.True(_db.Record(Entities.Task, "t1")!.IsDeleted);
        engine.Commit(new Edit(Entities.Task, "t1", "l1", Restore: true));
        Assert.False(_db.Record(Entities.Task, "t1")!.IsDeleted);
        await engine.SyncAsync();
    }

    private sealed class Fake : ISyncTransport
    {
        public bool Offline;
        public string? Reject;
        public List<Change> Pushed { get; } = [];
        public Queue<PullResponse> Pages { get; } = new();

        public Task<PullResponse> PullAsync(long cursor, CancellationToken ct = default) =>
            Task.FromResult(Pages.Count > 0 ? Pages.Dequeue() : new PullResponse { NextCursor = cursor });

        public Task<PushResponse> PushAsync(string deviceId, IReadOnlyList<Change> changes, CancellationToken ct = default)
        {
            if (Offline) throw new ApiException(ApiFailure.Network, "offline");
            Pushed.AddRange(changes);
            return Task.FromResult(new PushResponse
            {
                Results = [.. changes.Select(c => new ChangeResult(c.ChangeId, Reject is null ? "applied" : "rejected", Reject is null ? null : new(Reject)))],
            });
        }
    }
}
