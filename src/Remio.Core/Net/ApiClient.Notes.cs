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
