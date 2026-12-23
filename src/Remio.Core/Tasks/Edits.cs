using System.Globalization;
using Remio.Core.Sync;

namespace Remio.Core.Tasks;

/// The writes the task screens make, the same as on the other clients.
public static class Edits
{
    private static Dictionary<string, object?> Fields(params (string, object?)[] f) => f.ToDictionary(x => x.Item1, x => x.Item2);

    public static Edit Set(TaskItem t, params (string, object?)[] fields) => new(Entities.Task, t.Id, t.ListId, Fields(fields));

    public static Edit NewTask(string id, string listId, string title, string position, params (string, object?)[] extra) =>
        new(Entities.Task, id, listId, Fields([("title", title.Trim()), ("position", position), .. extra]));

    public static Edit NewList(string id, string name, string color, string position) =>
        new(Entities.List, id, id, Fields(("name", name.Trim()), ("color", color), ("position", position)));

    /// The tags of a typed line: reuses the list's tag of the same name, otherwise creates it.
    public static List<Edit> AddTags(Library lib, string taskId, string listId, IEnumerable<string> names)
    {
        var edits = new List<Edit>();
        foreach (var name in names)
        {
            var tagId = lib.Tags.FirstOrDefault(g => g.ListId == listId && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase))?.Id;
            if (tagId is null)
            {
                tagId = Uuid7.New();
                edits.Add(new(Entities.Tag, tagId, listId, Fields(("name", name))));
            }
            edits.Add(new(Entities.TaskTag, Uuid7.New(), listId, Fields(("task_id", taskId), ("tag_id", tagId))));
        }
        return edits;
    }

    /// Clearing the date clears the time too, a time needs a date.
    public static Edit SetDate(TaskItem t, string? date) =>
        date is null ? Set(t, ("remind_date", null), ("remind_time", null)) : Set(t, ("remind_date", date));

    /// A repeating task needs a date, so a task without one gets today.
    public static Edit SetRepeat(TaskItem t, RepeatRule? rule, string today) =>
        rule is null ? Set(t, ("repeat_rule", null))
        : t.RemindDate is null ? Set(t, ("repeat_rule", rule.Normalized().ToValue()), ("remind_date", today))
        : Set(t, ("repeat_rule", rule.Normalized().ToValue()));

    /// Completing or reopening. A recurring task gets a completion record for the occurrence plus the move to the next
    /// date in one batch (SYNC.md); the last occurrence completes the task for real.
    public static List<Edit> ToggleDone(TaskItem t, string userId, string today, DateTimeOffset? now = null, Func<string>? newId = null)
    {
        if (t.IsDone) return [Set(t, ("completed_at", null), ("completed_by", null))];
        var at = (now ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var done = new (string, object?)[] { ("completed_at", at), ("completed_by", userId) };
        if (!t.Recurring || t.Rule is null) return [Set(t, done)];
        var next = t.Rule.Advance(Day.Parse(t.RemindDate), Day.Parse(today)!.Value);
        var completion = new Edit(Entities.Completion, (newId ?? Uuid7.New)(), t.ListId,
            Fields([("task_id", t.Id), ("occurrence_date", t.RemindDate ?? today), .. done]));
        var move = next is { } n ? Set(t, ("remind_date", Day.Format(n.Date)), ("repeat_rule", n.Rule.ToValue())) : Set(t, done);
        return [completion, move];
    }

    /// Deleting goes to the trash (D-042) with the subtasks; restoring the same records is the Undo.
    public static List<Edit> Delete(IEnumerable<TaskItem> tasks) => tasks.Select(t => new Edit(Entities.Task, t.Id, t.ListId, Delete: true)).ToList();
    public static List<Edit> Restore(IEnumerable<TaskItem> tasks) => tasks.Select(t => new Edit(Entities.Task, t.Id, t.ListId, Restore: true)).ToList();
}
