using System.Text.Json;
using System.Text.Json.Serialization;

namespace Remio.Core.Sync;

public static class Entities
{
    public const string List = "list", ListMember = "list_member", Tag = "tag", Task = "task", TaskTag = "task_tag",
        Completion = "completion", Attachment = "attachment";

    public const string Calendar = "calendar", CalendarMember = "calendar_member", Event = "event", EventAlarm = "event_alarm",
        EventAttendee = "event_attendee", EventGuest = "event_guest", Link = "link";

    /// These travel with their calendar's id instead of a list's.
    public static bool InCalendar(string entity) =>
        entity is Calendar or CalendarMember or Event or EventAlarm or EventAttendee or EventGuest;

    /// What is asked for on pull; the server sends only tasks to a client that does not say.
    public const string Modules = "tasks,calendar,links";
}

/// One field value with its own HLC (D-005).
public sealed record Field([property: JsonPropertyName("v")] JsonElement V, [property: JsonPropertyName("hlc")] string Hlc);

/// A synced record as the server sends it.
public sealed class Rec
{
    [JsonPropertyName("entity")] public string Entity { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// The list or calendar the record belongs to.
    [JsonPropertyName("list_id")] public string? ListId { get; set; }
    [JsonPropertyName("calendar_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CalendarId { get; set; }
    /// Shared as free/busy only: the server holds back everything but the time.
    [JsonPropertyName("busy"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Busy { get; set; }
    [JsonPropertyName("seq")] public long Seq { get; set; }
    [JsonPropertyName("fields")] public Dictionary<string, Field> Fields { get; set; } = [];
    [JsonPropertyName("deleted")] public string? Deleted { get; set; }
    [JsonPropertyName("restored")] public string? Restored { get; set; }

    /// D-042: in the trash while the delete is newer than the last restore.
    [JsonIgnore]
    public bool IsDeleted => Deleted is not null && (Restored is null || Hlc.Compare(Deleted, Restored) > 0);

    public string? Text(string field) =>
        Fields.TryGetValue(field, out var f) && f.V.ValueKind == JsonValueKind.String ? f.V.GetString() : null;
    public bool Flag(string field) => Fields.TryGetValue(field, out var f) && f.V.ValueKind == JsonValueKind.True;
    public int? Number(string field) =>
        Fields.TryGetValue(field, out var f) && f.V.ValueKind == JsonValueKind.Number ? (int)f.V.GetDouble() : null;
    public long? Long(string field) =>
        Fields.TryGetValue(field, out var f) && f.V.ValueKind == JsonValueKind.Number ? f.V.GetInt64() : null;
    public JsonElement? Value(string field) =>
        Fields.TryGetValue(field, out var f) && f.V.ValueKind != JsonValueKind.Null ? f.V : null;
}

/// A local change waiting for push, idempotent through ChangeId (D-029).
public sealed class Change
{
    [JsonPropertyName("change_id")] public string ChangeId { get; set; } = "";
    [JsonPropertyName("entity")] public string Entity { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("list_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ListId { get; set; }
    [JsonPropertyName("calendar_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CalendarId { get; set; }
    [JsonPropertyName("fields")] public Dictionary<string, Field> Fields { get; set; } = [];
    [JsonPropertyName("deleted"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Deleted { get; set; }
    [JsonPropertyName("restored"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Restored { get; set; }

    public Rec AsRec() => new() { Entity = Entity, Id = Id, ListId = ListId ?? CalendarId, Fields = new(Fields), Deleted = Deleted, Restored = Restored };
}

/// A write to one record: the fields to set, or a delete (to the trash, D-042), or a restore.
public sealed record Edit(string Entity, string Id, string ListId, IReadOnlyDictionary<string, object?>? Fields = null,
    bool Delete = false, bool Restore = false);

public static class Merge
{
    private static string? Newer(string? a, string? b) =>
        a is null ? b : b is null ? a : Hlc.Compare(a, b) > 0 ? a : b;

    /// Per-field last-write-wins, delete and restore as two newest-wins registers: the server's rule (D-005, D-042),
    /// so a stale pull never undoes a newer local change.
    public static Rec Apply(Rec? existing, Rec incoming)
    {
        if (existing is null) return incoming;
        // access narrowed to free/busy: what was known before must go (only a server copy carries a seq)
        if (incoming.Busy && !existing.Busy && incoming.Seq >= existing.Seq) return incoming;
        var fields = new Dictionary<string, Field>(existing.Fields);
        foreach (var (name, f) in incoming.Fields)
            if (!fields.TryGetValue(name, out var cur) || Hlc.Compare(f.Hlc, cur.Hlc) > 0) fields[name] = f;
        return new Rec
        {
            Entity = existing.Entity,
            Id = existing.Id,
            ListId = existing.ListId ?? incoming.ListId,
            Seq = Math.Max(existing.Seq, incoming.Seq),
            Busy = incoming.Seq > 0 && incoming.Seq >= existing.Seq ? incoming.Busy : existing.Busy,
            Fields = fields,
            Deleted = Newer(existing.Deleted, incoming.Deleted),
            Restored = Newer(existing.Restored, incoming.Restored),
        };
    }
}
