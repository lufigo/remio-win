using System.Globalization;

namespace Remio.Core.Calendar;

/// Arithmetic on wire times ("YYYY-MM-DD" or "YYYY-MM-DDTHH:MM[:SS]"), free of zones, and the two ways between them
/// and instants.
public static class Wall
{
    private static readonly string[] Formats = ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];

    public static bool IsAllDay(string w) => w.Length == 10;

    public static DateTime Parse(string w) =>
        DateTime.TryParseExact(w, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTime.UnixEpoch;

    public static string Format(DateTime d, bool dateOnly) =>
        d.ToString(dateOnly ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);

    public static string Date(DateTime d) => Format(d, true);
    public static string Date(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateOnly Day(string w) => DateOnly.FromDateTime(Parse(w));

    /// Minutes from a to b.
    public static int Diff(string a, string b) => (int)Math.Floor((Parse(b) - Parse(a)).TotalMinutes);
    public static string Shift(string w, int minutes) => Format(Parse(w).AddMinutes(minutes), IsAllDay(w));
    public static string AddDays(string d, int n) => Date(Parse(d).AddDays(n));

    /// The IANA name of the computer's zone: the core and the server know no other. A Windows zone covers several
    /// countries, so the region set in Windows picks among them (Prague, not Budapest).
    public static string DeviceZone =>
        TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id : Iana(TimeZoneInfo.Local.Id) ?? "Etc/UTC";

    public static string? Iana(string windowsId) =>
        TimeZoneInfo.TryConvertWindowsIdToIanaId(windowsId, System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName, out var local) ? local
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(windowsId, out var id) ? id : null;

    public static TimeZoneInfo Zone(string? tz) =>
        tz is not null && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Local;

    /// The wall time of an instant in a zone (null: the device's, for floating times).
    public static string In(DateTimeOffset at, string? tz) => Format(TimeZoneInfo.ConvertTime(at, Zone(tz)).DateTime, false);

    /// The instant of a wall time in a zone; a time the clock skips moves forward, as in RFC 5545.
    public static DateTimeOffset Instant(string w, string? tz)
    {
        var zone = Zone(tz);
        var d = DateTime.SpecifyKind(Parse(w), DateTimeKind.Unspecified);
        var offset = zone.IsInvalidTime(d) ? zone.GetUtcOffset(d.AddHours(-3)) : zone.IsAmbiguousTime(d) ? zone.GetAmbiguousTimeOffsets(d).Max() : zone.GetUtcOffset(d);
        return new DateTimeOffset(d, offset);
    }
}
