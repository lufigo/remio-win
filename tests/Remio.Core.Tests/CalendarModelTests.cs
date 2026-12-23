using System.Text.Json;
using Remio.Core.Calendar;
using Remio.Core.Store;
using Remio.Core.Sync;

namespace Remio.Core.Tests;

public sealed class CalendarModelTests : IDisposable
{
    private const string Zone = "Europe/Prague";
    private static readonly DateTimeOffset From = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), To = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"remio-cal-{Guid.NewGuid():N}.db");
    private readonly LocalDatabase _db;
    private readonly SyncEngine _engine;
    private CalendarData? _data;

    public CalendarModelTests()
    {
        _db = new LocalDatabase(_path);
        _engine = new SyncEngine(_db, null!, "device");
        _engine.Commit(
            new Edit(Entities.Calendar, "cal", "cal", new Dictionary<string, object?> { ["name"] = "Home", ["position"] = "a", ["kind"] = "local" }),
            new Edit(Entities.CalendarMember, "me", "cal", new Dictionary<string, object?> { ["user_id"] = "u", ["role"] = "owner" }));
        var weekly = SeriesEdits.NewEvent("Standup", "2026-03-02T09:00", "2026-03-02T09:30", Zone);
        weekly["rrule"] = "FREQ=WEEKLY;COUNT=6";
        _engine.Commit(new Edit(Entities.Event, "e", "cal", weekly));
    }

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_path);
    }

    private CalendarData Data => _data = new CalendarData(_db.Records(), "u", _data);
    private IReadOnlyList<Occurrence> All => Data.Occurrences(From, To, Zone);
    private string[] Shown => All.Select(o => $"{o.Start[5..]} {o.Event.Title}").ToArray();
    private void Apply(List<Edit> edits) => _engine.Commit(edits);
    private static Dictionary<string, object?> Moved(string start, string end) => new() { ["start"] = start, ["end"] = end };

    [Fact]
    public void ThisOneMakesAnOverrideWithTheRestInherited()
    {
        var second = All[1];
        Apply(SeriesEdits.Change(Data, second, SeriesScope.This, Moved("2026-03-10T11:00", "2026-03-10T11:30")));
        Assert.Equal(6, All.Count);
        var changed = All[1];
        Assert.Equal(("2026-03-10T11:00:00", "Standup", "e"), (changed.Start, changed.Event.Title, changed.Master.Id));
        Assert.Equal(second.RecurrenceId, changed.RecurrenceId);
    }

    [Fact]
    public void AllMovesTheSeriesAndItsOverrides()
    {
        Apply(SeriesEdits.Change(Data, All[1], SeriesScope.This, new() { ["title"] = "Retro" }));
        Apply(SeriesEdits.Change(Data, All[0], SeriesScope.All, Moved("2026-03-02T10:00", "2026-03-02T10:30")));
        Assert.Equal(6, All.Count);
        Assert.All(All, o => Assert.Equal("10:00:00", o.Start[11..]));
        Assert.Equal("Retro", All[1].Event.Title);
    }

    [Fact]
    public void ThisAndFollowingSplitsTheSeriesAndSharesTheCount()
    {
        Apply(SeriesEdits.Change(Data, All[2], SeriesScope.Following, new() { ["title"] = "Planning" }));
        Assert.Equal(["03-02T09:00:00 Standup", "03-09T09:00:00 Standup", "03-16T09:00:00 Planning",
            "03-23T09:00:00 Planning", "03-30T09:00:00 Planning", "04-06T09:00:00 Planning"], Shown);
        Assert.Equal(2, All.Select(o => o.Master.Id).Distinct().Count());
    }

    [Fact]
    public void DeletingOneOrTheRest()
    {
        Apply(SeriesEdits.Remove(Data, All[1], SeriesScope.This));
        Assert.Equal(5, All.Count);
        Apply(SeriesEdits.Remove(Data, All[2], SeriesScope.Following));
        Assert.Equal(["03-02T09:00:00 Standup", "03-16T09:00:00 Standup"], Shown);
        Apply(SeriesEdits.Remove(Data, All[0], SeriesScope.All));
        Assert.Empty(All);
    }

    [Fact]
    public void CalendarRecordsGoOutWithTheirCalendarsId()
    {
        var change = _db.Outbox(100).First(c => c.Entity == Entities.Event);
        var json = JsonSerializer.SerializeToElement(change);
        Assert.Equal("cal", json.GetProperty("calendar_id").GetString());
        Assert.False(json.TryGetProperty("list_id", out _));
    }

    [Fact]
    public void PresetsAndTheEndOfARule()
    {
        Assert.Equal(EventRepeat.Biweekly, RepeatRules.Preset("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO"));
        Assert.Equal(EventRepeat.Custom, RepeatRules.Preset("FREQ=MONTHLY;BYDAY=2MO"));
        Assert.Equal("FREQ=WEEKLY;BYDAY=TU;COUNT=3", RepeatRules.Rule(EventRepeat.Weekly, "2026-03-03", "FREQ=DAILY;COUNT=3"));
        Assert.Equal("20260701T215959Z", RepeatRules.Until("2026-07-01T23:59:59", "2026-03-02T09:00", Zone));
    }

    [Fact]
    public void OverlappingEventsShareTheDay()
    {
        var at = (int h) => new DateTimeOffset(2026, 3, 2, h, 0, 0, TimeSpan.Zero);
        var placed = CalendarData.Layout(new[] { (9, 11), (10, 12), (13, 14) }, x => at(x.Item1), x => at(x.Item2));
        Assert.Equal([(0, 2), (1, 2), (0, 1)], placed.Select(p => (p.Column, p.Columns)));
    }
}
