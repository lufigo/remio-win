using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Remio.Core.Calendar;

/// The shared calendar core refused the input; the code is the one the server would answer with.
public sealed class CalCoreException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// A series as the core takes it: times in their wire form (a date, or a local time with its zone).
public sealed record SeriesIn(
    string Start, string End, string? StartTz = null, string? EndTz = null, string? Rrule = null,
    IReadOnlyList<string>? Rdates = null, IReadOnlyList<string>? Exdates = null);

/// A moved or changed occurrence of a series.
public sealed record OverrideIn(string Id, string RecurrenceId, string Start, string End, string? StartTz = null, string? EndTz = null);

public sealed record Expanded(
    string RecurrenceId, string Start, string? StartTz, string End, string? EndTz, DateTimeOffset StartUtc, DateTimeOffset EndUtc, string? OverrideId);

public sealed record SeriesBounds(DateTimeOffset StartUtc, DateTimeOffset? EndUtc);

public sealed record Holiday(string Date, string Key, string Name, bool DayOff);

public sealed record HolidayRegion(string Code, string Name);

/// Recurrence, time zones and holidays of `cal-core` (D-098), the same rules the server and the other clients follow.
public static class CalCore
{
    private const string Library = "remio_native";

    [DllImport(Library)] private static extern IntPtr remio_cal_call(byte[] op, nuint opLength, byte[] input, nuint inputLength, out nuint length);
    [DllImport(Library)] private static extern void remio_free(IntPtr reply, nuint length);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static JsonElement Call(string op, object input)
    {
        var name = Encoding.UTF8.GetBytes(op);
        var body = JsonSerializer.SerializeToUtf8Bytes(input, Json);
        var reply = remio_cal_call(name, (nuint)name.Length, body, (nuint)body.Length, out var length);
        byte[] bytes;
        try
        {
            bytes = new byte[(int)length];
            Marshal.Copy(reply, bytes, 0, bytes.Length);
        }
        finally { remio_free(reply, length); }
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.TryGetProperty("error", out var error))
            throw new CalCoreException(error.GetProperty("code").GetString()!, error.GetProperty("message").GetString()!);
        return doc.RootElement.GetProperty("ok").Clone();
    }

    private sealed record Expansion(List<Expanded> Occurrences, bool Truncated);

    /// The occurrences that touch the range; all-day and floating times are read in the viewer's zone (an IANA name).
    public static IReadOnlyList<Expanded> Expand(
        SeriesIn series, DateTimeOffset from, DateTimeOffset to, string viewerZone, IReadOnlyList<OverrideIn>? overrides = null, int limit = 1000) =>
        Call("expand", new { series, overrides = overrides ?? [], from = Instant(from), to = Instant(to), viewer_tz = viewerZone, limit })
            .Deserialize<Expansion>(Json)!.Occurrences;

    public static SeriesBounds Bounds(SeriesIn series) => Call("bounds", series).Deserialize<SeriesBounds>(Json)!;

    /// Throws when the times, zones or the rule of a series are not valid.
    public static void Validate(SeriesIn series) => Call("validate", series);

    public static string Describe(string rule, string start, string? startTz, string lang) =>
        Call("describe", new { rule, start, start_tz = startTz, lang }).GetString()!;

    public static IReadOnlyList<Holiday> Holidays(string region, int from, int to, string lang) =>
        Call("holidays", new { region, from, to, lang }).Deserialize<List<Holiday>>(Json)!;

    public static IReadOnlyList<HolidayRegion> HolidayRegions(string lang) =>
        Call("holidayRegions", new { lang }).Deserialize<List<HolidayRegion>>(Json)!;

    private static string Instant(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
