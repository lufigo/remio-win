using System.Text.Json;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio.Core.Store;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;

namespace Remio_App.Services;

/// The signed-in state of the app: server address, tokens, local database, sync.
public sealed class Session
{
#if DEBUG
    public const bool AllowLocalHttp = true; // the local test server only; releases are HTTPS only (D-022)
#else
    public const bool AllowLocalHttp = false;
#endif

    public static Session Current { get; } = new();

    private readonly string _folder = ApplicationData.Current.LocalFolder.Path;
    private readonly DpapiTokenStore _tokens;
    private CancellationTokenSource? _events;
    private readonly string _log;
    private Timer? _replan;

    public LocalDatabase Database { get; }
    public ApiClient? Api { get; private set; }
    public SyncEngine? Sync { get; private set; }

    /// Raised on any thread when the server no longer accepts the session.
    public event Action? SignedOut;

    private Session()
    {
        _tokens = new DpapiTokenStore(Path.Combine(_folder, "session.bin"));
        Database = new LocalDatabase(Path.Combine(_folder, "remio.db"));
        _log = Path.Combine(_folder, "sync.log");
        // several changes in a row plan the reminders once
        Database.Changed += () => _replan?.Change(500, Timeout.Infinite);
    }

    public static string Version
    {
        get
        {
            var v = Package.Current.Id.Version;
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    public static DeviceInfo Device => new(Environment.MachineName, "windows", Version);

    /// The remembered server, kept after signing out so the form opens on it.
    public Uri? Server
    {
        get => ApplicationData.Current.LocalSettings.Values["server"] is string s && Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : null;
        set => ApplicationData.Current.LocalSettings.Values["server"] = value?.ToString();
    }

    public string? UserId => Database.GetMeta("user_id");
    public DateTime? LastSync => DateTime.TryParse(Database.GetMeta("last_sync"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : null;
    /// The sync protocol for diagnostics: times and states, never task content.
    public string Log => _log;

    /// Raised on any thread with the name of an attachment the server refused.
    public event Action<string>? FileRefused;

    public void Replan()
    {
        try
        {
            var today = Day.Format(DateOnly.FromDateTime(DateTime.Now));
            if (IsSignedIn)
            {
                var records = Database.Records();
                Reminders.Plan(new Library(records, today), UserId, new CalendarData(records, UserId ?? ""));
            }
        }
        catch (Exception e) { Write("reminders " + e.GetType().Name); }
    }

    private void Write(string line)
    {
        try
        {
            if (new FileInfo(_log) is { Exists: true, Length: > 200_000 }) File.Delete(_log);
            File.AppendAllText(_log, $"{DateTime.Now:s} {line}\n");
        }
        catch (IOException) { }
    }

    private void OnSync(SyncState s)
    {
        Write($"{s.Status} {s.Code} pending={Database.Pending}");
        if (s.Status != SyncStatus.Idle) return;
        Database.SetMeta("last_sync", DateTime.Now.ToString("o"));
        _ = AfterSync();
    }

    private async Task AfterSync()
    {
        if (Api is not { } api) return;
        var library = new Library(Database.Records(), Day.Format(DateOnly.FromDateTime(DateTime.Now)));
        await FetchPeople(library, api);
        if (await Files.UploadAsync(library, api) is { } refused) FileRefused?.Invoke(refused);
    }

    /// Raised on any thread when the names of list members arrived.
    public event Action? PeopleChanged;

    private sealed record Members(string Of, List<ListPerson> People);

    private Members? Stored(string listId) =>
        Database.GetMeta("members:" + listId) is { } json ? JsonSerializer.Deserialize<Members>(json) : null;

    /// Members of a shared list, as last fetched, so their names show offline too.
    public IReadOnlyList<ListPerson> People(string listId) => Stored(listId)?.People ?? [];

    /// Names are not synced: they are fetched for shared lists whose membership changed (as on the web).
    private async Task FetchPeople(Library library, ApiClient api)
    {
        var changed = false;
        foreach (var list in library.Lists)
        {
            var ids = library.MembersOf(list.Id);
            var of = string.Join(",", ids);
            if (ids.Count < 2 || Stored(list.Id)?.Of == of) continue;
            try
            {
                var people = await api.MembersAsync(list.Id);
                Database.SetMeta("members:" + list.Id, JsonSerializer.Serialize(new Members(of, people)));
                changed = true;
            }
            catch (ApiException) { /* again after the next sync */ }
        }
        if (changed) PeopleChanged?.Invoke();
    }

    public async Task<Me> LoadProfileAsync(CancellationToken ct = default)
    {
        var me = await Api!.MeAsync(ct);
        Keep(me);
        return me;
    }

    public void Keep(Me me)
    {
        Database.SetMeta("user_name", me.DisplayName ?? me.Email ?? "");
        Database.SetMeta("user_email", me.Email ?? "");
        Database.SetMeta("user_id", me.Id);
    }
    public bool IsSignedIn => Server is not null && _tokens.Load() is not null;

    public ApiClient Client(Uri server)
    {
        var client = new ApiClient(server, _tokens);
        client.SignedOut += () => { Stop(); SignedOut?.Invoke(); };
        return client;
    }

    /// Starts syncing with the stored tokens; works offline.
    public void Start()
    {
        Stop();
        var tokens = _tokens.Load()!;
        Api = Client(Server!);
        Sync = new SyncEngine(Database, Api, tokens.DeviceId ?? "");
        Sync.StateChanged += OnSync;
        // again every hour: a reminder further ahead than the schedule holds gets its turn
        _replan = new Timer(_ => Replan(), null, 500, Timeout.Infinite);
        _events = new CancellationTokenSource();
        _ = Run(Api, Sync, _events.Token);
    }

    private async Task Run(ApiClient api, SyncEngine sync, CancellationToken ct)
    {
        try
        {
            if (UserId is null || Database.GetMeta("user_email") is null) await LoadProfileAsync(ct);
        }
        catch (Exception e) when (e is ApiException or OperationCanceledException) { /* offline: next start */ }
        await sync.SyncAsync();
        while (!ct.IsCancellationRequested)
        {
            try { await api.ListenAsync(sync.SyncAsync, ct, NotesStore.Current.RefreshAsync); }
            catch (ApiException e) when (e.Failure == ApiFailure.SignedOut) { return; }
            catch (Exception e) when (e is ApiException or HttpRequestException or IOException or OperationCanceledException) { }
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct); }
            catch (OperationCanceledException) { return; }
            await sync.SyncAsync();
        }
    }

    private void Stop()
    {
        _events?.Cancel();
        _events = null;
        _replan?.Dispose();
        _replan = null;
    }

    public async Task SignOutAsync()
    {
        Stop();
        if (Api is not null && Api.IsSignedIn) await Api.LogoutAsync();
        Reminders.Clear();
        Files.Erase();
        NotesStore.Current.Erase();
        File.Delete(_log);
        Database.EraseAll();
        Api = null;
        Sync = null;
    }
}
