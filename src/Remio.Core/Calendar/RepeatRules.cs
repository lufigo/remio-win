using System.Globalization;

namespace Remio.Core.Calendar;

public enum EventRepeat { None, Daily, Weekdays, Weekly, Biweekly, Monthly, Yearly, Custom }

/// The presets the editor offers; anything else shows as the core's description of the rule.
public static class RepeatRules
{
    private static readonly string[] Days = ["MO", "TU", "WE", "TH", "FR", "SA", "SU"];
    private static readonly HashSet<string> Known = ["FREQ", "INTERVAL", "BYDAY", "UNTIL", "COUNT", "WKST", "BYMONTHDAY", "BYMONTH"];

    private static Dictionary<string, string> Parts(string? rule) =>
        (rule ?? "").Split(';').Select(p => p.Split('=', 2)).Where(kv => kv.Length == 2).ToDictionary(kv => kv[0], kv => kv[1]);

    public static EventRepeat Preset(string? rule)
    {
        if (string.IsNullOrEmpty(rule)) return EventRepeat.None;
        var p = Parts(rule);
        if (p.Keys.Any(k => !Known.Contains(k))) return EventRepeat.Custom;
        var interval = p.GetValueOrDefault("INTERVAL", "1");
        var by = p.GetValueOrDefault("BYDAY");
        return p.GetValueOrDefault("FREQ") switch
        {
            "DAILY" when interval == "1" && by is null => EventRepeat.Daily,
            "WEEKLY" when interval == "1" && by == "MO,TU,WE,TH,FR" => EventRepeat.Weekdays,
            "WEEKLY" when by is null || !by.Contains(',') => interval switch { "1" => EventRepeat.Weekly, "2" => EventRepeat.Biweekly, _ => EventRepeat.Custom },
            "MONTHLY" when interval == "1" && by is null => EventRepeat.Monthly,
            "YEARLY" when interval == "1" && by is null => EventRepeat.Yearly,
            _ => EventRepeat.Custom,
        };
    }

    /// The rule for a preset, keeping the end (UNTIL or COUNT) of the old rule.
    public static string? Rule(EventRepeat preset, string start, string? old)
    {
        if (preset == EventRepeat.Custom) return old;
        var day = Days[((int)Wall.Parse(start).DayOfWeek + 6) % 7];
        var basis = preset switch
        {
            EventRepeat.Daily => "FREQ=DAILY",
            EventRepeat.Weekdays => "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR",
            EventRepeat.Weekly => $"FREQ=WEEKLY;BYDAY={day}",
            EventRepeat.Biweekly => $"FREQ=WEEKLY;INTERVAL=2;BYDAY={day}",
            EventRepeat.Monthly => "FREQ=MONTHLY",
            EventRepeat.Yearly => "FREQ=YEARLY",
            _ => null,
        };
        if (basis is null) return null;
        return string.Join(';', (old ?? "").Split(';').Where(p => p.StartsWith("UNTIL=") || p.StartsWith("COUNT=")).Prepend(basis));
    }

    /// UNTIL for the last moment that may still start an occurrence, given as a wall time in the series' zone. RFC 5545:
    /// a date for all-day series, UTC for zoned ones, local time for floating ones.
    public static string Until(string wall, string start, string? startTz)
    {
        static string Compact(string w) => w.Replace("-", "").Replace(":", "");
        if (Wall.IsAllDay(start)) return Compact(wall[..10]);
        var w = wall.Length == 16 ? wall + ":00" : wall;
        return startTz is null ? Compact(w) : Wall.Instant(w, startTz).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
    }
}
