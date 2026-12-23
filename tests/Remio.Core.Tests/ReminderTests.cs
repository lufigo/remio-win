using System.Text.Json;
using Remio.Core.Sync;
using Remio.Core.Tasks;
using Xunit;

namespace Remio.Core.Tests;

public class ReminderTests
{
    private static Rec Record(string entity, string id, params (string Name, object? Value)[] fields) => new()
    {
        Entity = entity, Id = id, ListId = "l",
        Fields = fields.ToDictionary(f => f.Name, f => new Field(JsonSerializer.SerializeToElement(f.Value), "1.0.a")),
    };

    private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0);

    private static List<PlannedReminder> Plan(params Rec[] tasks) =>
        ReminderPlan.Upcoming(new Library([Record(Entities.List, "l", ("name", "List")), .. tasks], "2026-12-23"), "me", Now, new(9, 0));

    [Fact]
    public void EarlyReminderAndAllDayHour()
    {
        var plan = Plan(
            Record(Entities.Task, "timed", ("remind_date", "2026-12-23"), ("remind_time", "12:00"), ("early_offset_min", 30)),
            Record(Entities.Task, "allday", ("remind_date", "2026-12-24")));
        Assert.Equal([new DateTime(2026, 12, 23, 11, 30, 0), new(2026, 12, 23, 12, 0, 0), new(2026, 12, 24, 9, 0, 0)], plan.Select(r => r.At));
    }

    [Fact]
    public void OnlyFutureOpenRemindersOfThisUser()
    {
        var plan = Plan(
            Record(Entities.Task, "past", ("remind_date", "2026-12-23"), ("remind_time", "8:00")),
            Record(Entities.Task, "done", ("remind_date", "2026-12-24"), ("completed_at", "2026-12-23T08:00:00Z")),
            Record(Entities.Task, "others", ("remind_date", "2026-12-24"), ("assignee_id", "x")),
            Record(Entities.Task, "theirs", ("remind_date", "2026-12-24"), ("created_by", "x")),
            Record(Entities.Task, "given", ("remind_date", "2026-12-24"), ("created_by", "x"), ("assignee_id", "me")));
        Assert.Equal(["given"], plan.Select(r => r.Task.Id));
    }
}
