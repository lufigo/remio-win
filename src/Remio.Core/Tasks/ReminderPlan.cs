namespace Remio.Core.Tasks;

/// One notification to show at a local time. Due is the reminder itself, At is earlier for an early reminder.
public sealed record PlannedReminder(TaskItem Task, DateTime At, DateTime Due)
{
    public bool Early => At != Due;
}

public static class ReminderPlan
{
    /// The reminders still ahead that belong to this user: the assignee's, or the creator's when nobody is assigned.
    /// A task without a time rings at the all-day hour (D-009).
    public static List<PlannedReminder> Upcoming(Library lib, string? userId, DateTime now, TimeOnly allDay, int max = 200)
    {
        var all = new List<PlannedReminder>();
        foreach (var t in lib.Tasks.Concat(lib.Subtasks.SelectMany(g => g)))
        {
            if (t.IsDone || Day.Parse(t.RemindDate) is not { } day) continue;
            var mine = t.AssigneeId is { } a ? a == userId : t.CreatedBy is null || t.CreatedBy == userId;
            if (!mine) continue;
            var time = TimeOnly.TryParse(t.RemindTime, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : allDay;
            var due = day.ToDateTime(time);
            if (t.EarlyOffsetMin is > 0 and var early && due.AddMinutes(-early) > now) all.Add(new(t, due.AddMinutes(-early), due));
            if (due > now) all.Add(new(t, due, due));
        }
        return all.OrderBy(r => r.At).Take(max).ToList();
    }
}
