using Remio.Core.Sync;

namespace Remio.Core.Tasks;

public sealed record TaskList(string Id, string Name, string? Color, string? Icon, string Position);

public sealed record TaskItem
{
    public required string Id { get; init; }
    public required string ListId { get; init; }
    public string Title { get; init; } = "";
    public string Notes { get; init; } = "";
    public string? RemindDate { get; init; }
    public string? RemindTime { get; init; }
    public bool Urgent { get; init; }
    public bool Flagged { get; init; }
    public int Priority { get; init; }
    public string? CompletedAt { get; init; }
    public string Position { get; init; } = "";
    public string? ParentId { get; init; }
    public bool Recurring { get; init; }
    public RepeatRule? Rule { get; init; }
    public string? AssigneeId { get; init; }
    public string? CreatedBy { get; init; }
    public int? EarlyOffsetMin { get; init; }

    public bool IsDone => CompletedAt is not null;
    public bool IsOverdue(string today) => !IsDone && RemindDate is not null && string.CompareOrdinal(RemindDate, today) < 0;

    public bool IsIn(Smart smart, string today) => smart == Smart.Done ? IsDone : !IsDone && smart switch
    {
        Smart.Today => RemindDate is not null && string.CompareOrdinal(RemindDate, today) <= 0,
        Smart.Scheduled => RemindDate is not null,
        Smart.Urgent => Urgent,
        _ => true,
    };

    public static TaskItem From(Rec r) => new()
    {
        Id = r.Id, ListId = r.ListId ?? "", Title = r.Text("title") ?? "", Notes = r.Text("notes") ?? "",
        RemindDate = r.Text("remind_date"), RemindTime = r.Text("remind_time"), Urgent = r.Flag("urgent"), Flagged = r.Flag("flagged"),
        Priority = r.Number("priority") ?? 0, CompletedAt = r.Text("completed_at"), Position = r.Text("position") ?? "",
        ParentId = r.Text("parent_id"), Recurring = r.Value("repeat_rule") is not null, Rule = RepeatRule.Parse(r.Value("repeat_rule")),
        AssigneeId = r.Text("assignee_id"), CreatedBy = r.Text("created_by"), EarlyOffsetMin = r.Number("early_offset_min"),
    };
}

public sealed record FileItem(string Id, string ListId, string TaskId, string Name, string Mime, long Size, string Sha256, bool Uploaded);

/// Smart lists are computed on the client (DATA-MODEL.md), the same five as on every client.
public enum Smart { Today, Scheduled, All, Urgent, Done }

public sealed record Tag(string Id, string ListId, string Name, string? Color);

/// A deleted list or task still restorable (D-042).
public sealed record Trashed(string Entity, string Id, string ListId, string Title, DateTimeOffset DeletedAt);

/// Everything the task screens show, built from the local records in one pass.
public sealed class Library
{
    public string Today { get; }
    public IReadOnlyList<TaskList> Lists { get; }
    /// Live top-level tasks of live lists.
    public IReadOnlyList<TaskItem> Tasks { get; }
    /// Live subtasks by parent id.
    public ILookup<string, TaskItem> Subtasks { get; }

    /// Live tags of each task, sorted by name; a task_tag whose tag or task is gone is ignored.
    public ILookup<string, Tag> TagsOf { get; }
    public IReadOnlyList<Tag> Tags { get; }
    /// Attachments by task id, by name.
    public ILookup<string, FileItem> Files { get; }
    private readonly List<Rec> _members;

    /// Newest first; a task of a deleted list is restored with its list.
    public IReadOnlyList<Trashed> Trash { get; }

    public Library(IEnumerable<Rec> records, string today)
    {
        Today = today;
        var every = records as IReadOnlyList<Rec> ?? records.ToList();
        var live = every.Where(r => !r.IsDeleted).ToList();
        Lists = live.Where(r => r.Entity == Entities.List)
            .Select(r => new TaskList(r.Id, r.Text("name") ?? "", r.Text("color"), r.Text("icon"), r.Text("position") ?? ""))
            .OrderBy(l => l.Position, StringComparer.Ordinal).ThenBy(l => l.Id, StringComparer.Ordinal).ToList();
        var ids = Lists.Select(l => l.Id).ToHashSet();
        var all = live.Where(r => r.Entity == Entities.Task && r.ListId is not null && ids.Contains(r.ListId)).Select(TaskItem.From).ToList();
        Subtasks = all.Where(t => t.ParentId is not null)
            .OrderBy(t => t.Position, StringComparer.Ordinal).ToLookup(t => t.ParentId!);
        Tasks = all.Where(t => t.ParentId is null)
            .OrderBy(t => t.Position, StringComparer.Ordinal).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
        Tags = live.Where(r => r.Entity == Entities.Tag && r.ListId is not null && ids.Contains(r.ListId))
            .Select(r => new Tag(r.Id, r.ListId!, r.Text("name") ?? "", r.Text("color"))).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var byId = Tags.ToDictionary(g => g.Id);
        TagsOf = live.Where(r => r.Entity == Entities.TaskTag && byId.ContainsKey(r.Text("tag_id") ?? ""))
            .Select(r => (Task: r.Text("task_id") ?? "", Tag: byId[r.Text("tag_id")!]))
            .OrderBy(x => x.Tag.Name, StringComparer.CurrentCultureIgnoreCase).ToLookup(x => x.Task, x => x.Tag);
        Files = live.Where(r => r.Entity == Entities.Attachment && r.ListId is not null && ids.Contains(r.ListId))
            .Select(r => new FileItem(r.Id, r.ListId!, r.Text("task_id") ?? "", r.Text("filename") ?? "", r.Text("mime") ?? "",
                r.Long("size_bytes") ?? 0, r.Text("sha256") ?? "", r.Text("status") == "uploaded"))
            .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToLookup(f => f.TaskId);
        _members = live.Where(r => r.Entity == Entities.ListMember).ToList();
        Trash = every.Where(r => r.IsDeleted && (r.Entity == Entities.List || (r.Entity == Entities.Task && r.ListId is not null && ids.Contains(r.ListId) && r.Text("parent_id") is null)))
            .Select(r => new Trashed(r.Entity, r.Id, r.ListId ?? r.Id, r.Text(r.Entity == Entities.List ? "name" : "title") ?? "",
                DateTimeOffset.FromUnixTimeMilliseconds(Hlc.Parse(r.Deleted!)?.Wall ?? 0)))
            .OrderByDescending(t => t.DeletedAt).ToList();
    }

    /// False only when the synced membership says so: a list just made here has no member record yet.
    public bool IsMemberOnly(string listId, string? userId) =>
        _members.Any(m => m.ListId == listId && m.Text("user_id") == userId && m.Text("role") == "member");

    public List<string> MembersOf(string listId) =>
        _members.Where(m => m.ListId == listId).Select(m => m.Text("user_id") ?? "").Where(u => u.Length > 0)
            .Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();

    public TaskList? List(string id) => Lists.FirstOrDefault(l => l.Id == id);
    public TaskItem? Task(string id) => Tasks.Concat(Subtasks.SelectMany(g => g)).FirstOrDefault(t => t.Id == id);

    /// In the order the web shows them: by date and time, done ones newest first.
    public List<TaskItem> In(Smart smart)
    {
        var t = Tasks.Where(x => x.IsIn(smart, Today));
        return smart switch
        {
            Smart.Done => t.OrderByDescending(x => x.CompletedAt, StringComparer.Ordinal).ToList(),
            Smart.All or Smart.Urgent => t.ToList(),
            _ => t.OrderBy(x => x.RemindDate ?? "", StringComparer.Ordinal).ThenBy(x => x.RemindTime ?? "99:99", StringComparer.Ordinal)
                .ThenBy(x => x.Position, StringComparer.Ordinal).ToList(),
        };
    }

    public List<TaskItem> OpenIn(string listId) => Tasks.Where(t => t.ListId == listId && !t.IsDone).ToList();
    public List<TaskItem> DoneIn(string listId) =>
        Tasks.Where(t => t.ListId == listId && t.IsDone).OrderByDescending(t => t.CompletedAt, StringComparer.Ordinal).ToList();
    public int Count(Smart smart) => Tasks.Count(t => t.IsIn(smart, Today));
    public int Count(string listId) => Tasks.Count(t => t.ListId == listId && !t.IsDone);

    public string NextTaskPosition(string listId) =>
        FractionalIndex.Between(Tasks.Where(t => t.ListId == listId && t.Position.Length > 0).Max(t => t.Position), null);
    public string NextListPosition() => FractionalIndex.Between(Lists.Where(l => l.Position.Length > 0).Max(l => l.Position), null);
}
