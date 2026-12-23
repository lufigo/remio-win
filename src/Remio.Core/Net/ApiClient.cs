using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Remio.Core.Sync;

namespace Remio.Core.Net;

public enum ApiFailure { Server, Network, Decoding, SignedOut }

public sealed class ApiException(ApiFailure failure, string code, int status = 0) : Exception($"{failure}: {code}")
{
    public ApiFailure Failure { get; } = failure;
    public string Code { get; } = code;
    public int Status { get; } = status;
}

/// What the sync engine needs from the server, tests use a fake.
public interface ISyncTransport
{
    Task<PullResponse> PullAsync(long cursor, CancellationToken ct = default);
    Task<PushResponse> PushAsync(string deviceId, IReadOnlyList<Change> changes, CancellationToken ct = default);
}

/// REST client of one remio server (server/api/v1/), after api/openapi.yaml. Refreshes the access token once on 401,
/// one refresh at a time: a second use of a rotated refresh token would revoke the device.
public sealed partial class ApiClient : ISyncTransport
{
    private readonly HttpClient _http;
    private readonly ITokenStore _tokens;
    private readonly SemaphoreSlim _refresh = new(1, 1);

    public Uri Server { get; }
    public event Action? SignedOut;

    public ApiClient(Uri server, ITokenStore tokens, HttpMessageHandler? handler = null)
    {
        Server = server;
        _tokens = tokens;
        // no redirects: the Authorization header must never follow one to another host or to plain HTTP
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public bool IsSignedIn => _tokens.Load() is not null;

    public Task<Health> HealthAsync(CancellationToken ct = default) => Send<Health>(HttpMethod.Get, "health", auth: false, ct: ct);
    public Task<AuthConfig> AuthConfigAsync(CancellationToken ct = default) => Send<AuthConfig>(HttpMethod.Get, "auth/config", auth: false, ct: ct);

    public async Task LoginAsync(string email, string password, DeviceInfo device, CancellationToken ct = default) =>
        Keep(await Send<TokenResponse>(HttpMethod.Post, "auth/login", new { email, password, device }, auth: false, ct: ct));

    /// True when signed in at once, false when the account waits for the link in the e-mail.
    public async Task<bool> RegisterAsync(string name, string email, string password, DeviceInfo device, CancellationToken ct = default)
    {
        var t = await Send<TokenResponse>(HttpMethod.Post, "auth/register", new { name, email, password, device }, auth: false, ct: ct);
        if (t.AccessToken is null) return false;
        Keep(t);
        return true;
    }

    public async Task ExchangeAsync(string code, string verifier, string redirectUri, DeviceInfo device, CancellationToken ct = default) =>
        Keep(await Send<TokenResponse>(HttpMethod.Post, "auth/token",
            new { code, code_verifier = verifier, redirect_uri = redirectUri, device }, auth: false, ct: ct));

    private sealed record Forgot(bool? Mail);

    /// Returns false when the server sends no e-mails.
    public async Task<bool> ForgotPasswordAsync(string email, CancellationToken ct = default) =>
        (await Send<Forgot>(HttpMethod.Post, "auth/password/forgot", new { email }, auth: false, ct: ct)).Mail ?? false;

    public async Task ResendVerificationAsync(string email, CancellationToken ct = default) =>
        await Send<JsonElement>(HttpMethod.Post, "auth/verify/resend", new { email }, auth: false, ct: ct);

    public Task<Me> MeAsync(CancellationToken ct = default) => Send<Me>(HttpMethod.Get, "me", ct: ct);

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try { await Send<JsonElement>(HttpMethod.Post, "auth/logout", ct: ct); }
        catch (ApiException) { /* best effort: the tokens are forgotten anyway */ }
        _tokens.Save(null);
    }

    public Task<PullResponse> PullAsync(long cursor, CancellationToken ct = default) =>
        Send<PullResponse>(HttpMethod.Get, $"sync/pull?cursor={cursor}&limit=500&modules={Entities.Modules}", ct: ct);

    public Task<PushResponse> PushAsync(string deviceId, IReadOnlyList<Change> changes, CancellationToken ct = default) =>
        Send<PushResponse>(HttpMethod.Post, "sync/push", new { device_id = deviceId, changes }, ct: ct);

    /// One SSE connection (GET sync/events): calls onSeq per sync event and onNotes when the notes tree changed,
    /// returns when the server closes it.
    public async Task ListenAsync(Func<Task> onSeq, CancellationToken ct, Func<Task>? onNotes = null)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var req = Request(HttpMethod.Get, "sync/events", null, auth: true);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                if (!await RefreshAsync(req.Headers.Authorization?.Parameter, ct)) throw new ApiException(ApiFailure.SignedOut, "signed_out");
                continue;
            }
            if (!res.IsSuccessStatusCode) throw new ApiException(ApiFailure.Server, "events", (int)res.StatusCode);
            using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(ct));
            var type = "message";
            while (true)
            {
                // the server pings every 25 s, a silent stream is a dead one
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(90));
                var line = await reader.ReadLineAsync(idle.Token);
                if (line is null) return;
                if (line.StartsWith("event:")) type = line[6..].Trim();
                else if (line.StartsWith("data:")) { if (type == "seq") await onSeq(); else if (type == "notes" && onNotes is not null) await onNotes(); type = "message"; }
            }
        }
    }

    private void Keep(TokenResponse t)
    {
        if (t.AccessToken is null || t.RefreshToken is null) throw new ApiException(ApiFailure.Decoding, "missing_tokens");
        _tokens.Save(new Tokens(t.AccessToken, t.RefreshToken, t.DeviceId));
    }

    private HttpRequestMessage Request(HttpMethod method, string path, object? body, bool auth)
    {
        var req = new HttpRequestMessage(method, Server.ToString().TrimEnd('/') + "/api/v1/" + path);
        if (body is not null) req.Content = JsonContent.Create(body, body.GetType());
        if (auth && _tokens.Load() is { } t) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.Access);
        return req;
    }

    private async Task<(int Status, string Body, string? Token)> Perform(HttpMethod method, string path, object? body, bool auth, CancellationToken ct)
    {
        using var req = Request(method, path, body, auth);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var res = await _http.SendAsync(req, timeout.Token);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(timeout.Token), req.Headers.Authorization?.Parameter);
        }
        catch (HttpRequestException e) { throw new ApiException(ApiFailure.Network, e.HttpRequestError.ToString()); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ApiException(ApiFailure.Network, "timeout"); }
    }

    private async Task<T> Send<T>(HttpMethod method, string path, object? body = null, bool auth = true, CancellationToken ct = default)
    {
        var (status, text, used) = await Perform(method, path, body, auth, ct);
        if (status == 401 && auth)
        {
            if (!await RefreshAsync(used, ct)) throw new ApiException(ApiFailure.SignedOut, "signed_out");
            (status, text, _) = await Perform(method, path, body, auth, ct);
            if (status == 401) throw new ApiException(ApiFailure.SignedOut, "signed_out");
        }
        if (status is < 200 or >= 300)
        {
            var code = status == 429 ? "rate" : ErrorCode(text);
            throw new ApiException(ApiFailure.Server, code, status);
        }
        try { return JsonSerializer.Deserialize<T>(text.Length == 0 ? "{}" : text, JsonSerializerOptions.Web)!; }
        catch (JsonException) { throw new ApiException(ApiFailure.Decoding, "decoding", status); }
    }

    private static string ErrorCode(string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            return d.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "error";
        }
        catch (JsonException) { return "error"; }
    }

    /// True when new tokens are stored. A rejected refresh token signs the device out, a network failure does not.
    private async Task<bool> RefreshAsync(string? rejected, CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            var current = _tokens.Load();
            if (current is null) { SignedOut?.Invoke(); return false; }
            if (rejected is not null && current.Access != rejected) return true; // another call refreshed meanwhile
            // not cancellable by the caller: losing the answer would burn the rotating refresh token
            var (status, text, _) = await Perform(HttpMethod.Post, "auth/refresh", new { refresh_token = current.Refresh }, false, CancellationToken.None);
            if (status is 401 or 403) { _tokens.Save(null); SignedOut?.Invoke(); return false; }
            if (status is < 200 or >= 300) throw new ApiException(ApiFailure.Server, "refresh", status);
            var t = JsonSerializer.Deserialize<TokenResponse>(text, JsonSerializerOptions.Web);
            if (t?.AccessToken is null || t.RefreshToken is null) throw new ApiException(ApiFailure.Decoding, "missing_tokens");
            _tokens.Save(new Tokens(t.AccessToken, t.RefreshToken, t.DeviceId ?? current.DeviceId));
            return true;
        }
        finally { _refresh.Release(); }
    }
}
