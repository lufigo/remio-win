using System.Text.Json;
using Remio.Core.Sync;
using Remio.Core.Tasks;

namespace Remio.Core.Tests;

/// The cases of web/test/smart.test.ts and recurrence.test.ts (through the Apple tests).
public class TaskTests
{
    private static DateOnly D(string s) => Day.Parse(s)!.Value;
    private static SmartParsed P(string s) => SmartEntry.Parse(s, D("2026-11-28")); // a Saturday

    [Fact]
    public void SmartDesignExample()
    {
        var r = P("Dobít O2 zítra v 12 každý rok #live");
        Assert.Equal("Dobít O2", r.Title);
        Assert.Equal(["live"], r.Tags);
        Assert.Equal(D("2026-11-29"), r.RemindDate);
        Assert.Equal("12:00", r.RemindTime);
        Assert.Equal(new RepeatRule("year"), r.RepeatRule);
    }

    [Fact]
    public void SmartCases()
    {
        var en = P("Call dentist tomorrow at 5pm every 2 weeks");
        Assert.Equal(("Call dentist", "17:00"), (en.Title, en.RemindTime));
        Assert.Equal(new RepeatRule("week", 2), en.RepeatRule);
        Assert.Equal(2, P("Koupit mléko !!").Priority);
        Assert.True(P("Koupit mléko").IsEmpty);
        Assert.Equal(D("2026-12-05"), P("schůzka v sobotu").RemindDate);
        Assert.Equal(D("2026-11-30"), P("schůzka v pondělí").RemindDate);
        Assert.Equal(D("2026-12-04"), P("meeting on friday").RemindDate);
        Assert.Equal(D("2026-12-05"), P("faktura 5. 12.").RemindDate);
        Assert.Equal(D("2027-03-01"), P("daně 1.3.").RemindDate);
        Assert.Equal("31.2. nic", P("31.2. nic").Title);
        Assert.Equal(D("2027-01-15"), P("x 2027-01-15").RemindDate);
        Assert.Equal(D("2026-12-01"), P("x za 3 dny").RemindDate);
        Assert.Equal(new RepeatRule("month", Monthday: 28), P("nájem každý měsíc").RepeatRule);
        Assert.Equal((D("2026-11-28"), "09:30"), (P("zavolat 9:30").RemindDate, P("zavolat 9:30").RemindTime));
        Assert.Equal("kód v 99", P("kód v 99").Title);
        Assert.Equal("zítra", P("zítra").Title);
        Assert.Equal(D("2026-12-12"), P("úkol za 2 týdny").RemindDate);
        Assert.Equal(D("2026-12-01"), P("report in 3 days").RemindDate);
        Assert.Equal(new RepeatRule("day"), P("x denně").RepeatRule);
        Assert.Equal("00:00", P("x at 12am").RemindTime);
        Assert.Equal(["x"], P("a #x #X b").Tags);
    }

    [Theory]
    [InlineData("day", 3, "2026-11-29", "2026-12-02")]
    [InlineData("week", 2, "2026-12-30", "2027-01-13")]
    [InlineData("month", 1, "2026-12-15", "2027-01-15")]
    [InlineData("month", 13, "2026-01-10", "2027-02-10")]
    [InlineData("year", 1, "2028-02-29", "2029-02-28")]
    [InlineData("year", 4, "2024-02-29", "2028-02-29")]
    public void Step(string freq, int interval, string from, string expected) =>
        Assert.Equal(D(expected), new RepeatRule(freq, interval).Step(D(from)));

    [Fact]
    public void StepWeekdaysAndMonthEnd()
    {
        var mw = new RepeatRule("week", Weekdays: [1, 3]);
        Assert.Equal(D("2026-12-02"), mw.Step(D("2026-11-30")));
        Assert.Equal(D("2026-12-07"), mw.Step(D("2026-12-02")));
        Assert.Equal(D("2026-12-14"), (mw with { Interval = 2 }).Step(D("2026-12-02")));
        var m = new RepeatRule("month", Monthday: 31);
        Assert.Equal(D("2027-02-28"), m.Step(D("2027-01-31")));
        Assert.Equal(D("2027-03-31"), m.Step(D("2027-02-28")));
    }

    [Fact]
    public void Advance()
    {
        var today = D("2026-11-28");
        var day = new RepeatRule("day");
        Assert.Equal(D("2026-11-29"), day.Advance(D("2026-11-20"), today)!.Value.Date);
        Assert.Equal(D("2026-12-06"), day.Advance(D("2026-12-05"), today)!.Value.Date);
        Assert.Equal(D("2026-12-05"), new RepeatRule("week", CompletionMode: true).Advance(D("2026-10-01"), today)!.Value.Date);
        var twice = day with { End = new(RepeatEndType.Count, Count: 2) };
        var a = twice.Advance(today, today)!.Value;
        Assert.Equal(1, a.Rule.Ending.Count);
        Assert.Null(a.Rule.Advance(a.Date, a.Date));
        Assert.Null((day with { End = new(RepeatEndType.Date, D("2026-11-29")) }).Advance(D("2026-11-29"), D("2026-11-29")));
    }

    [Fact]
    public void RuleRoundTripAndGarbage()
    {
        var r = new RepeatRule("week", 2, [1, 3], End: new(RepeatEndType.Count, Count: 5));
        Assert.Equal(r, RepeatRule.Parse(JsonSerializer.SerializeToElement(r.ToValue())));
        foreach (var bad in new[] { """{"freq":"hour"}""", """{"freq":"day","interval":0}""", """{"freq":"week","weekdays":[8]}""" })
            Assert.Null(RepeatRule.Parse(JsonDocument.Parse(bad).RootElement));
    }

    private static Rec Rec(string entity, string id, string listId, params (string, object?)[] f) => new()
    {
        Entity = entity, Id = id, ListId = listId,
        Fields = f.ToDictionary(x => x.Item1, x => new Field(JsonSerializer.SerializeToElement(x.Item2), "1.0000.x")),
    };

    [Fact]
    public void SmartListsAndRecurringCompletion()
    {
        var weekly = new RepeatRule("week").ToValue();
        var lib = new Library(
        [
            Rec("list", "l1", "l1", ("name", "Domů"), ("position", "a1")),
            Rec("task", "late", "l1", ("remind_date", "2026-12-10"), ("position", "a1")),
            Rec("task", "now", "l1", ("remind_date", "2026-12-11"), ("remind_time", "09:00"), ("position", "a2"), ("repeat_rule", weekly)),
            Rec("task", "later", "l1", ("remind_date", "2026-12-20"), ("urgent", true), ("position", "a3")),
            Rec("task", "sub", "l1", ("parent_id", "now")),
            Rec("task", "orphan", "gone", ("position", "a1")),
        ], "2026-12-11");
        Assert.Equal(["late", "now"], lib.In(Smart.Today).Select(t => t.Id));
        Assert.Equal(["later"], lib.In(Smart.Urgent).Select(t => t.Id));
        Assert.Equal(3, lib.Count(Smart.All));
        Assert.Single(lib.Subtasks["now"]);
        Assert.True(string.CompareOrdinal(lib.NextTaskPosition("l1"), "a3") > 0);

        var edits = Edits.ToggleDone(lib.Task("now")!, "u1", "2026-12-11", newId: () => "c1");
        Assert.Equal(["completion", "task"], edits.Select(e => e.Entity));
        Assert.Equal("2026-12-18", edits[1].Fields!["remind_date"]);
        Assert.False(edits[1].Fields!.ContainsKey("completed_at"));
    }
}
