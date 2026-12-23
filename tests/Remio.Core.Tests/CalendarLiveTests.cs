using System.Text.Json;
using Remio.Core.Calendar;
using Remio.Core.Net;
using Remio.Core.Store;
using Remio.Core.Sync;

namespace Remio.Core.Tests;

/// Against the local test server only: runs when tests/local-server.example.json and the server are there.
public class CalendarLiveTests
{
    private sealed class MemoryTokens : ITokenStore
    {
        private Tokens? _tokens;
        public Tokens? Load() => _tokens;
        public void Save(Tokens? tokens) => _tokens = tokens;
    }

    [Fact]
    public async Task AnEventReachesAnotherDevice()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../local-server.example.json");
        if (!File.Exists(file)) return;
        var account = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
        var api = new ApiClient(new Uri("http://localhost:3000"), new MemoryTokens());
        try
        {
            await api.LoginAsync(account.GetProperty("email").GetString()!, account.GetProperty("password").GetString()!,
                new DeviceInfo("test", "windows", "0.1.0"));
        }
        catch (ApiException e) when (e.Failure == ApiFailure.Network) { return; }
        var me = await api.MeAsync();

        var paths = new[] { 1, 2 }.Select(i => Path.Combine(Path.GetTempPath(), $"remio-cal-{Guid.NewGuid():N}.db")).ToList();
        using var first = new LocalDatabase(paths[0]);
        using var second = new LocalDatabase(paths[1]);
        var a = new SyncEngine(first, api, me.DeviceId!);
        await a.SyncAsync();
        var mine = new CalendarData(first.Records(), me.Id).DefaultCalendar;
        Assert.NotNull(mine); // the first calendar pull makes one

        var id = Uuid7.New();
        var fields = SeriesEdits.NewEvent("Live test", "2026-03-02T09:00", "2026-03-02T10:00", "Europe/Prague");
        fields["rrule"] = "FREQ=DAILY;COUNT=3";
        a.Commit(new Edit(Entities.Event, id, mine.Id, fields));
        await a.SyncAsync();
        Assert.Equal(new SyncState(SyncStatus.Idle), a.State);

        var b = new SyncEngine(second, api, me.DeviceId!);
        await b.SyncAsync();
        var data = new CalendarData(second.Records(), me.Id);
        var from = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var shown = data.Occurrences(from, from.AddDays(10), "Europe/Prague").Where(o => o.Master.Id == id).ToList();
        Assert.Equal(3, shown.Count);

        b.Commit(SeriesEdits.Remove(data, shown[0], SeriesScope.All));
        await b.SyncAsync();
        Assert.Equal(new SyncState(SyncStatus.Idle), b.State);
    }
}
