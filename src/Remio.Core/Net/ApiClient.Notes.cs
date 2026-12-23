using System.Text.Json;
using Remio.Core.Notes;

namespace Remio.Core.Net;

/// The notes tree is plain REST (NOTES.md): writes need the server, reading works from the saved copy.
public sealed partial class ApiClient
{
    public Task<NotesTreeData> NotesTreeAsync(CancellationToken ct = default) => Send<NotesTreeData>(HttpMethod.Get, "notes/tree", ct: ct);
    public Task<NotesTrash> NotesTrashAsync(CancellationToken ct = default) => Send<NotesTrash>(HttpMethod.Get, "notes/trash", ct: ct);

    private Task NotesWrite(HttpMethod method, string path, object? body = null) => Send<JsonElement>(method, "notes/" + path, body);

    public Task CreateCollectionAsync(string id, string name, string? color, string position) =>
        NotesWrite(HttpMethod.Post, "collections", new { id, name, color, position });

    public Task PatchCollectionAsync(string id, IReadOnlyDictionary<string, object?> fields) => NotesWrite(HttpMethod.Patch, $"collections/{id}", fields);
    public Task DeleteCollectionAsync(string id) => NotesWrite(HttpMethod.Delete, $"collections/{id}");
    public Task RestoreCollectionAsync(string id) => NotesWrite(HttpMethod.Post, $"collections/{id}/restore");

    public Task CreateNodeAsync(string id, string collectionId, string? parentId, string kind, string title, string position) =>
        NotesWrite(HttpMethod.Post, "nodes", new { id, collection_id = collectionId, parent_id = parentId, kind, title, position });

    public Task PatchNodeAsync(string id, IReadOnlyDictionary<string, object?> fields) => NotesWrite(HttpMethod.Patch, $"nodes/{id}", fields);
    public Task DeleteNodeAsync(string id) => NotesWrite(HttpMethod.Delete, $"nodes/{id}");
    public Task RestoreNodeAsync(string id) => NotesWrite(HttpMethod.Post, $"nodes/{id}/restore");

    /// The access token for the notes WebSocket; refreshed first when the server has just refused `rejected`.
    public async Task<string?> SocketTokenAsync(string? rejected, CancellationToken ct)
    {
        if (rejected is not null && !await RefreshAsync(rejected, ct)) return null;
        return _tokens.Load()?.Access;
    }
}

/// What stands around a note: properties, links to it, comments and people.
public sealed partial class ApiClient
{
    public Task<NoteInfo> NoteInfoAsync(string noteId) => Send<NoteInfo>(HttpMethod.Get, $"notes/nodes/{noteId}/info");

    public Task CreatePropertyAsync(string collectionId, string id, string name, string type, IEnumerable<string> options, string position) =>
        NotesWrite(HttpMethod.Post, $"collections/{collectionId}/properties",
            new { id, name, type, options = options.Select(o => new { name = o, color = (string?)null }), position });

    public Task<List<NoteComment>> NoteCommentsAsync(string noteId) => Send<List<NoteComment>>(HttpMethod.Get, $"notes/nodes/{noteId}/comments");

    public Task AddNoteCommentAsync(string noteId, string id, string? parentId, string body, string? quote)
    {
        var fields = new Dictionary<string, object> { ["id"] = id, ["body"] = body };
        if (parentId is not null) fields["parent_id"] = parentId;
        if (quote is not null) fields["quote"] = quote;
        return NotesWrite(HttpMethod.Post, $"nodes/{noteId}/comments", fields);
    }

    public Task ResolveNoteCommentAsync(string id, bool resolved) => NotesWrite(HttpMethod.Patch, $"comments/{id}", new { resolved });
    public Task DeleteNoteCommentAsync(string id) => NotesWrite(HttpMethod.Delete, $"comments/{id}");

    public Task<List<NotePerson>> CollectionMembersAsync(string collectionId) =>
        Send<List<NotePerson>>(HttpMethod.Get, $"notes/collections/{collectionId}/members");

    public Task<List<NotePerson>> NoteSharesAsync(string noteId) => Send<List<NotePerson>>(HttpMethod.Get, $"notes/nodes/{noteId}/shares");
}

public sealed partial class ApiClient
{
    public async Task<NoteFile> UploadNoteFileAsync(string noteId, string path, CancellationToken ct = default)
    {
        using var res = await Transfer(HttpMethod.Post, $"notes/nodes/{noteId}/files?name={Uri.EscapeDataString(Path.GetFileName(path))}", () =>
        {
            var content = new StreamContent(File.OpenRead(path));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            return content;
        }, ct);
        return JsonSerializer.Deserialize<NoteFile>(await res.Content.ReadAsStringAsync(ct), JsonSerializerOptions.Web)!;
    }
}

/// Search, mentions, sharing and public links.
public sealed partial class ApiClient
{
    public Task<List<NoteSearchHit>> SearchNotesAsync(string query, CancellationToken ct = default) =>
        Send<List<NoteSearchHit>>(HttpMethod.Get, "notes/search?q=" + Uri.EscapeDataString(query), ct: ct);

    public Task<List<NoteMention>> NoteMentionsAsync() => Send<List<NoteMention>>(HttpMethod.Get, "notes/mentions");

    public Task SetNoteShareAsync(string noteId, string userId, string role) => NotesWrite(HttpMethod.Put, $"nodes/{noteId}/shares/{userId}", new { role });
    public Task RemoveNoteShareAsync(string noteId, string userId) => NotesWrite(HttpMethod.Delete, $"nodes/{noteId}/shares/{userId}");

    public Task<List<NoteLink>> NoteLinksAsync(string noteId) => Send<List<NoteLink>>(HttpMethod.Get, $"notes/nodes/{noteId}/links");

    /// The answer carries the address of the link; it is never given again.
    public Task<NoteLink> CreateNoteLinkAsync(string noteId, string? password, DateTimeOffset? expires)
    {
        var fields = new Dictionary<string, object>();
        if (password is not null) fields["password"] = password;
        if (expires is { } at) fields["expires_at"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        return Send<NoteLink>(HttpMethod.Post, $"notes/nodes/{noteId}/links", fields);
    }

    public Task RevokeNoteLinkAsync(string id) => NotesWrite(HttpMethod.Delete, $"links/{id}");
}

/// Versions, templates, export and import.
public sealed partial class ApiClient
{
    public Task<List<NoteVersion>> NoteVersionsAsync(string noteId) => Send<List<NoteVersion>>(HttpMethod.Get, $"notes/nodes/{noteId}/versions");
    public Task SaveNoteVersionAsync(string noteId) => NotesWrite(HttpMethod.Post, $"nodes/{noteId}/versions", new { });
    public Task<JsonElement> NoteVersionAsync(string id) => Send<JsonElement>(HttpMethod.Get, "notes/versions/" + id);
    public Task RestoreNoteVersionAsync(string id) => NotesWrite(HttpMethod.Post, $"versions/{id}/restore", new { });

    public Task InstantiateNoteAsync(string templateId, string id, string? parentId, string position) =>
        NotesWrite(HttpMethod.Post, $"nodes/{templateId}/instantiate", new { id, parent_id = parentId, position });

    public Task DuplicateNoteAsync(string noteId, string id, string position, string title) =>
        NotesWrite(HttpMethod.Post, $"nodes/{noteId}/duplicate", new { id, position, title });

    /// Markdown of one note or folder ("nodes") or of a whole collection ("collections"): a .md file, or a .zip when there is more.
    public async Task<(byte[] Data, bool Zip)> ExportNotesAsync(string what, string id, CancellationToken ct = default)
    {
        using var res = await Transfer(HttpMethod.Get, $"notes/{what}/{id}/markdown", null, ct);
        return (await res.Content.ReadAsByteArrayAsync(ct), res.Content.Headers.ContentType?.MediaType == "application/zip");
    }

    public async Task ImportNotesAsync(string collectionId, string? parentId, string path, CancellationToken ct = default)
    {
        var data = await File.ReadAllBytesAsync(path, ct);
        var to = $"notes/collections/{collectionId}/import?name={Uri.EscapeDataString(Path.GetFileName(path))}" + (parentId is null ? "" : "&parent_id=" + parentId);
        using var res = await Transfer(HttpMethod.Post, to, () =>
        {
            var content = new ByteArrayContent(data);
            content.Headers.ContentType = new("application/octet-stream");
            return content;
        }, ct);
    }
}
