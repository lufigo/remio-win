using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Remio.Core.Net;

public sealed record Person(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("display_name")] string? DisplayName);

public sealed record ListPerson(
    [property: JsonPropertyName("user_id")] string UserId,
    [property: JsonPropertyName("display_name")] string? DisplayName,
    [property: JsonPropertyName("role")] string Role);

/// Calls that need the server: sharing, attachment files and the account.
public sealed partial class ApiClient
{
    public Task<List<Person>> SearchPeopleAsync(string query, CancellationToken ct = default) =>
        Send<List<Person>>(HttpMethod.Get, "users/search?q=" + Uri.EscapeDataString(query), ct: ct);

    public Task<List<ListPerson>> MembersAsync(string listId, CancellationToken ct = default) =>
        Send<List<ListPerson>>(HttpMethod.Get, $"lists/{listId}/members", ct: ct);

    public Task AddMemberAsync(string listId, string userId, CancellationToken ct = default) =>
        Send<JsonElement>(HttpMethod.Post, $"lists/{listId}/members", new { user_id = userId }, ct: ct);

    public Task RemoveMemberAsync(string listId, string userId, CancellationToken ct = default) =>
        Send<JsonElement>(HttpMethod.Delete, $"lists/{listId}/members/{userId}", ct: ct);

    public Task<Me> RenameAsync(string name, CancellationToken ct = default) =>
        Send<Me>(HttpMethod.Patch, "me", new { display_name = name }, ct: ct);

    public async Task ChangePasswordAsync(string current, string next, CancellationToken ct = default) =>
        await Send<JsonElement>(HttpMethod.Post, "me/password", new { current_password = current, new_password = next }, ct: ct);

    public async Task DeleteAccountAsync(string password, CancellationToken ct = default)
    {
        await Send<JsonElement>(HttpMethod.Delete, "me", new { password }, ct: ct);
        _tokens.Save(null);
    }

    public async Task UploadAsync(string attachmentId, string path, CancellationToken ct = default)
    {
        using var res = await Transfer(HttpMethod.Put, "attachments/" + attachmentId, () =>
        {
            var content = new StreamContent(File.OpenRead(path));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return content;
        }, ct);
    }

    public Task DownloadAsync(string attachmentId, string path, CancellationToken ct = default) =>
        SaveAsync("attachments/" + attachmentId, path, ct);

    public Task DownloadNoteFileAsync(string fileId, string path, CancellationToken ct = default) =>
        SaveAsync("notes/files/" + fileId, path, ct);

    private async Task SaveAsync(string from, string path, CancellationToken ct)
    {
        using var res = await Transfer(HttpMethod.Get, from, null, ct);
        var part = path + ".part";
        await using (var file = File.Create(part)) await res.Content.CopyToAsync(file, ct);
        File.Move(part, path, true);
    }

    private async Task<HttpResponseMessage> Transfer(HttpMethod method, string from, Func<HttpContent>? content, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var req = Request(method, from, null, auth: true);
            req.Content = content?.Invoke();
            HttpResponseMessage res;
            try { res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException e) { throw new ApiException(ApiFailure.Network, e.HttpRequestError.ToString()); }
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 && await RefreshAsync(req.Headers.Authorization?.Parameter, ct))
            {
                res.Dispose();
                continue;
            }
            if (res.IsSuccessStatusCode) return res;
            var status = (int)res.StatusCode;
            var code = ErrorCode(await res.Content.ReadAsStringAsync(ct));
            res.Dispose();
            throw new ApiException(ApiFailure.Server, code, status);
        }
    }
}
