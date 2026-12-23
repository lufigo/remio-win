using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Remio.Core.Notes;

public sealed record PropOption(string Name, string? Color);

/// A property a note may carry (D-062, D-063). The types are those of the server: text, number, date, checkbox,
/// select, multi, url, user and note.
public sealed record PropDef
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public List<PropOption> Options { get; init; } = [];
    public string Position { get; init; } = "a0";
}

public sealed record NoteRef(string Id, string Title);

/// GET /notes/nodes/:id/info: what the panel shows besides the live values.
public sealed record NoteInfo
{
    [JsonPropertyName("updated_at")] public string UpdatedAt { get; init; } = "";
    public int Words { get; init; }
    public List<PropDef> Properties { get; init; } = [];
    public List<NoteRef> Backlinks { get; init; } = [];
}

public sealed record NoteComment
{
    public required string Id { get; init; }
    [JsonPropertyName("parent_id")] public string? ParentId { get; init; }
    [JsonPropertyName("author_id")] public string? AuthorId { get; init; }
    public string? Author { get; init; }
    public string Body { get; init; } = "";
    public string? Quote { get; init; }
    [JsonPropertyName("created_at")] public string CreatedAt { get; init; } = "";
    [JsonPropertyName("resolved_at")] public string? ResolvedAt { get; init; }
}

public sealed record NoteThread(NoteComment Root, List<NoteComment> Replies)
{
    public bool Resolved => Root.ResolvedAt is not null;

    public static List<NoteThread> Of(IReadOnlyList<NoteComment> comments) =>
        comments.Where(c => c.ParentId is null)
            .Select(root => new NoteThread(root, comments.Where(c => c.ParentId == root.Id).ToList()))
            .ToList();
}

/// Someone who can open the note, as the member and share lists give them.
public sealed record NotePerson(
    [property: JsonPropertyName("user_id")] string UserId, [property: JsonPropertyName("display_name")] string DisplayName, string Role);

/// Values of the "props" map of a note. An empty value stays in the map as null: the property is on the note.
public static class Props
{
    public const string Map = "props";

    public static string Text(JsonNode? value) => value is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    public static double? Number(JsonNode? value) => value is JsonValue v && v.TryGetValue(out double d) ? d : null;

    public static bool Checked(JsonNode? value) => value is JsonValue v && v.TryGetValue(out bool b) && b;

    public static List<string> Many(JsonNode? value) =>
        value is JsonArray a ? a.Select(Text).Where(s => s.Length > 0).ToList() : [];

    public static DateOnly? Date(JsonNode? value) =>
        DateOnly.TryParseExact(Text(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// The definitions this note carries, in their order.
    public static List<PropDef> Shown(IEnumerable<PropDef> defs, JsonObject values) =>
        defs.Where(d => values.ContainsKey(d.Id)).ToList();
}

/// What the server says about an uploaded file; `Kind` is "image" or "file".
public sealed record NoteFile(string Id, string Name, string Kind, long Size);

public sealed record NoteSearchHit(string Id, string Title, [property: JsonPropertyName("collection_id")] string CollectionId, string Snippet);

public sealed record NoteMention(string Id, string Title, [property: JsonPropertyName("updated_at")] string UpdatedAt);

public sealed record NoteLink
{
    public required string Id { get; init; }
    [JsonPropertyName("created_at")] public string CreatedAt { get; init; } = "";
    [JsonPropertyName("expires_at")] public string? ExpiresAt { get; init; }
    [JsonPropertyName("has_password")] public bool HasPassword { get; init; }
    public string? Path { get; init; }
}

public sealed record NoteVersion(
    string Id, string Reason, [property: JsonPropertyName("created_at")] string CreatedAt, [property: JsonPropertyName("created_by")] string? CreatedBy);
