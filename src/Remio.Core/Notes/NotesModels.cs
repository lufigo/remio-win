using System.Text.Json.Serialization;

namespace Remio.Core.Notes;

/// The notes tree as the server sends it (GET /notes/tree); roles are "owner", "editor" and "viewer".
public sealed record NoteCollection(string Id, string Name, string? Color, string? Icon, string Position, string Role)
{
    [JsonIgnore] public bool CanEdit => Role != "viewer";
    [JsonIgnore] public bool IsOwner => Role == "owner";
}

public sealed record NoteNode
{
    public required string Id { get; init; }
    [JsonPropertyName("collection_id")] public required string CollectionId { get; init; }
    [JsonPropertyName("parent_id")] public string? ParentId { get; init; }
    public required string Kind { get; init; } // "folder" or "note"
    public string Title { get; init; } = "";
    public string? Icon { get; init; }
    public string? Color { get; init; }
    public string Position { get; init; } = "a0";
    public bool Template { get; init; }
    [JsonPropertyName("updated_at")] public string? UpdatedAt { get; init; }
    public string? Preview { get; init; }
    [JsonPropertyName("edited_at")] public string? EditedAt { get; init; }

    [JsonIgnore] public bool IsNote => Kind == "note";
    [JsonIgnore] public string? ChangedAt => EditedAt ?? UpdatedAt;
}

public sealed record SharedNote
{
    public required string Id { get; init; }
    public string Title { get; init; } = "";
    public string Role { get; init; } = "viewer";
    [JsonPropertyName("shared_by")] public string SharedBy { get; init; } = "";
    [JsonPropertyName("updated_at")] public string? UpdatedAt { get; init; }
    public string? Preview { get; init; }
    [JsonPropertyName("edited_at")] public string? EditedAt { get; init; }

    [JsonIgnore] public string? ChangedAt => EditedAt ?? UpdatedAt;
}

public sealed record NotesTreeData(List<NoteCollection> Collections, List<NoteNode> Nodes, List<SharedNote>? Shared = null);

public sealed record TrashedCollection(string Id, string Name, string? Color, [property: JsonPropertyName("deleted_at")] string DeletedAt);

public sealed record TrashedNode(string Id, [property: JsonPropertyName("collection_id")] string CollectionId, string Kind, string Title,
    [property: JsonPropertyName("deleted_at")] string DeletedAt);

public sealed record NotesTrash(List<TrashedCollection> Collections, List<TrashedNode> Nodes)
{
    [JsonIgnore] public int Count => Collections.Count + Nodes.Count;
}
