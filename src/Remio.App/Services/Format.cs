using System.Globalization;

namespace Remio_App.Services;

/// Dates and times as the design writes them: "12. 12. 2026" and "9:00" in Czech.
public static class Format
{
    private static CultureInfo Culture => CultureInfo.CurrentUICulture;
    public static bool Czech => Culture.TwoLetterISOLanguageName == "cs";

    public static string Date(DateOnly d, bool year) =>
        Czech ? d.ToString(year ? "d'. 'M'. 'yyyy" : "d'. 'M'.'", Culture) : d.ToString(year ? "d" : "m", Culture);

    public static string Time(string? hhmm) =>
        TimeOnly.TryParse(hhmm, CultureInfo.InvariantCulture, out var t) ? t.ToString("H:mm", CultureInfo.InvariantCulture) : "";
}
