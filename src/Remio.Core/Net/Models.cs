using System.Text.Json.Serialization;
using Remio.Core.Sync;

namespace Remio.Core.Net;

public sealed record OidcConfig(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("issuer")] string Issuer,
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("scopes")] string[]? Scopes);

/// How to sign in to a server (D-075).
public sealed record AuthConfig(
    [property: JsonPropertyName("oidc")] OidcConfig? Oidc,
    [property: JsonPropertyName("local")] bool Local,
    [property: JsonPropertyName("registration")] bool Registration,
    [property: JsonPropertyName("mail")] bool Mail,
    [property: JsonPropertyName("setup")] bool Setup);

public sealed record Health([property: JsonPropertyName("version")] string? Version);

public sealed record DeviceInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("app_version")] string AppVersion);

public sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("status")] string? Status);

public sealed record Me(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("display_name")] string? DisplayName,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("device_id")] string? DeviceId);

public sealed record ListRemoved(
    [property: JsonPropertyName("list_id")] string ListId,
    [property: JsonPropertyName("seq")] long Seq);

public sealed record CalendarRemoved(
    [property: JsonPropertyName("calendar_id")] string CalendarId,
    [property: JsonPropertyName("seq")] long Seq);

public sealed class PullResponse
{
    [JsonPropertyName("records")] public List<Rec> Records { get; set; } = [];
    [JsonPropertyName("list_removed")] public List<ListRemoved> ListRemoved { get; set; } = [];
    [JsonPropertyName("calendar_removed")] public List<CalendarRemoved> CalendarRemoved { get; set; } = [];
    [JsonPropertyName("next_cursor")] public long NextCursor { get; set; }
    [JsonPropertyName("has_more")] public bool HasMore { get; set; }
    [JsonPropertyName("server_hlc")] public string? ServerHlc { get; set; }
}

public sealed record ChangeError([property: JsonPropertyName("code")] string? Code);

public sealed record ChangeResult(
    [property: JsonPropertyName("change_id")] string? ChangeId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("error")] ChangeError? Error);

public sealed class PushResponse
{
    [JsonPropertyName("results")] public List<ChangeResult> Results { get; set; } = [];
    [JsonPropertyName("server_hlc")] public string? ServerHlc { get; set; }
}

public sealed record Tokens(
    [property: JsonPropertyName("access")] string Access,
    [property: JsonPropertyName("refresh")] string Refresh,
    [property: JsonPropertyName("device_id")] string? DeviceId);

/// Access and refresh token are saved together: a rotated refresh token must never be stored without its access token.
public interface ITokenStore
{
    Tokens? Load();
    void Save(Tokens? tokens);
}
