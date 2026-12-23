using System.Text.Json;
using System.Text.Json.Serialization;

namespace Remio.Core.Net;

public sealed record EventAttendee(
    [property: JsonPropertyName("user_id")] string UserId,
    [property: JsonPropertyName("response")] string? Response,
    [property: JsonPropertyName("display_name")] string? DisplayName);

public sealed record EventPeople(
    [property: JsonPropertyName("organizer")] Person? Organizer,
    [property: JsonPropertyName("attendees")] List<EventAttendee> Attendees);

/// Whether the server may mail invitations to addresses outside it (D-107).
public sealed record Invitations([property: JsonPropertyName("enabled")] bool Enabled);

public sealed record BusyBlock(
    [property: JsonPropertyName("start")] DateTimeOffset Start,
    [property: JsonPropertyName("end")] DateTimeOffset End);

public sealed record UserBusy(
    [property: JsonPropertyName("user_id")] string UserId,
    [property: JsonPropertyName("known")] bool Known,
    [property: JsonPropertyName("busy")] List<BusyBlock> Busy);

public sealed record FreeBusy([property: JsonPropertyName("users")] List<UserBusy> Users);

/// My free/busy settings: what counts, who sees it and the working hours ("1" Monday … "7" Sunday).
public sealed class Availability
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("visibility")] public string Visibility { get; set; } = "nobody";
    [JsonPropertyName("calendar_ids")] public List<string> CalendarIds { get; set; } = [];
    [JsonPropertyName("hours")] public Dictionary<string, List<List<string>>>? Hours { get; set; }
    [JsonPropertyName("timezone")] public string? Timezone { get; set; }
    [JsonPropertyName("free_busy_allowed")] public bool Allowed { get; set; } = true;
}

public sealed partial class ApiClient
{
    public Task<EventPeople> AttendeesAsync(string calendarId, string eventId, CancellationToken ct = default) =>
        Send<EventPeople>(HttpMethod.Get, $"calendars/{calendarId}/events/{eventId}/attendees", ct: ct);

    public Task<Invitations> InvitationsAsync(CancellationToken ct = default) => Send<Invitations>(HttpMethod.Get, "calendar/invitations", ct: ct);

    public Task<FreeBusy> FreeBusyAsync(IReadOnlyList<string> userIds, DateTimeOffset from, DateTimeOffset to, string? exceptEvent = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["user_ids"] = userIds, ["from"] = from.UtcDateTime, ["to"] = to.UtcDateTime };
        if (exceptEvent is not null) body["exclude_event_id"] = exceptEvent;
        return Send<FreeBusy>(HttpMethod.Post, "calendar/freebusy", body, ct: ct);
    }

    public Task<Availability> AvailabilityAsync(CancellationToken ct = default) => Send<Availability>(HttpMethod.Get, "calendar/availability", ct: ct);

    public Task<Availability> SaveAvailabilityAsync(Availability a, CancellationToken ct = default) =>
        Send<Availability>(HttpMethod.Put, "calendar/availability",
            new { enabled = a.Enabled, visibility = a.Visibility, calendar_ids = a.CalendarIds, hours = a.Hours, timezone = a.Timezone }, ct: ct);
}

public sealed partial class ApiClient
{
    /// The calendar's other routes (sharing, sources, import, bookings): small answers the screens read field by field.
    public Task<JsonElement> JsonAsync(HttpMethod method, string path, object? body = null, CancellationToken ct = default) =>
        Send<JsonElement>(method, path, body, ct: ct);
}
