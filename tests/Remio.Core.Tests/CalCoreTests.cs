using Remio.Core.Calendar;

namespace Remio.Core.Tests;

public sealed class CalCoreTests
{
    private static readonly DateTimeOffset From = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), To = new(2026, 4, 5, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AWeeklySeriesKeepsItsWallTimeOverTheClockChange()
    {
        var series = new SeriesIn("2026-03-23T09:00:00", "2026-03-23T10:00:00", "Europe/Prague", "Europe/Prague", "FREQ=WEEKLY;COUNT=2");
        var all = CalCore.Expand(series, From, To, "Europe/Prague");
        Assert.Equal([8, 7], all.Select(o => o.StartUtc.Hour));
        Assert.Equal("2026-03-30T09:00:00", all[1].Start);
    }

    [Fact]
    public void AnOverrideReplacesItsOccurrence()
    {
        var series = new SeriesIn("2026-03-02", "2026-03-03", Rrule: "FREQ=DAILY;COUNT=3", Exdates: ["2026-03-02"]);
        var all = CalCore.Expand(series, From, To, "Europe/Prague", [new("o1", "2026-03-03", "2026-03-10", "2026-03-11")]);
        Assert.Equal(["2026-03-04", "2026-03-10"], all.Select(o => o.Start).Order());
        Assert.Equal("o1", all.Single(o => o.Start == "2026-03-10").OverrideId);
    }

    [Fact]
    public void BadInputIsRefusedWithACode()
    {
        var e = Assert.Throws<CalCoreException>(() => CalCore.Validate(new SeriesIn("2026-03-02", "2026-03-03", Rrule: "FREQ=NEVER")));
        Assert.NotEmpty(e.Code);
    }

    [Fact]
    public void HolidaysAndTheirRegions()
    {
        Assert.Contains(CalCore.Holidays("CZ", 2026, 2026, "cs"), h => h.Date == "2026-12-24" && h.DayOff);
        Assert.Equal("CZ", CalCore.HolidayRegions("cs")[0].Code, ignoreCase: true);
    }
}
