using System.Globalization;
using System.Text.Json;

namespace Remio.Core.Tasks;

/// Calendar dates without a time zone, "YYYY-MM-DD" (floating time, D-009).
public static class Day
{
    public static DateOnly? Parse(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    public static string Format(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    /// ISO weekday, 1 = Monday … 7 = Sunday.
    public static int Weekday(DateOnly d) => ((int)d.DayOfWeek + 6) % 7 + 1;
}

public enum RepeatEndType { Never, Date, Count }

/// Count means occurrences still to come INCLUDING the current one: completing the last one finishes the task.
public sealed record RepeatEnd(RepeatEndType Type, DateOnly? Date = null, int Count = 0)
{
    public static readonly RepeatEnd Never = new(RepeatEndType.Never);
}

public enum RepeatPreset { None, Day, Week, Biweek, Month, Year, Custom }

/// repeat_rule (DATA-MODEL.md). Weekdays are ISO numbers. Port of web/src/lib/recurrence.ts with its test cases.
public sealed record RepeatRule(string Freq, int Interval = 1, IReadOnlyList<int>? Weekdays = null, int? Monthday = null,
    bool CompletionMode = false, RepeatEnd? End = null)
{
    public RepeatEnd Ending => End ?? RepeatEnd.Never;

    public bool Equals(RepeatRule? o) => o is not null && Freq == o.Freq && Interval == o.Interval && Monthday == o.Monthday
        && CompletionMode == o.CompletionMode && Ending == o.Ending && (Weekdays ?? []).SequenceEqual(o.Weekdays ?? []);
    public override int GetHashCode() => HashCode.Combine(Freq, Interval, Monthday, CompletionMode, Ending);

    /// The value of the repeat_rule field.
    public Dictionary<string, object> ToValue()
    {
        var o = new Dictionary<string, object> { ["freq"] = Freq, ["interval"] = Interval, ["mode"] = CompletionMode ? "completion" : "schedule" };
        if (Weekdays is not null) o["weekdays"] = Weekdays.ToArray();
        if (Monthday is { } m) o["monthday"] = m;
        o["end"] = Ending.Type switch
        {
            RepeatEndType.Date => new Dictionary<string, object> { ["type"] = "date", ["date"] = Day.Format(Ending.Date!.Value) },
            RepeatEndType.Count => new Dictionary<string, object> { ["type"] = "count", ["count"] = Ending.Count },
            _ => new Dictionary<string, object> { ["type"] = "never" },
        };
        return o;
    }

    private static int? Int(JsonElement v, int min, int max) =>
        v.ValueKind == JsonValueKind.Number && v.GetDouble() is var n && n == Math.Floor(n) && n >= min && n <= max ? (int)n : null;

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// Reads a rule written by any client; anything unusable gives null.
    public static RepeatRule? Parse(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } r) return null;
        var freq = Str(r, "freq");
        if (freq is not ("day" or "week" or "month" or "year")) return null;
        var interval = 1;
        if (r.TryGetProperty("interval", out var iv))
        {
            if (Int(iv, 1, 999) is not { } i) return null;
            interval = i;
        }
        int[]? weekdays = null;
        if (r.TryGetProperty("weekdays", out var wd) && wd.ValueKind == JsonValueKind.Array)
        {
            var w = new SortedSet<int>();
            foreach (var x in wd.EnumerateArray())
            {
                if (Int(x, 1, 7) is not { } d) return null;
                w.Add(d);
            }
            if (w.Count > 0) weekdays = [.. w];
        }
        int? monthday = null;
        if (r.TryGetProperty("monthday", out var md) && md.ValueKind != JsonValueKind.Null)
        {
            if (Int(md, 1, 31) is not { } d) return null;
            monthday = d;
        }
        var end = RepeatEnd.Never;
        if (r.TryGetProperty("end", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            switch (Str(e, "type"))
            {
                case "date":
                    if (Day.Parse(Str(e, "date")) is not { } date) return null;
                    end = new(RepeatEndType.Date, date);
                    break;
                case "count":
                    if (!e.TryGetProperty("count", out var c) || Int(c, 1, 9999) is not { } count) return null;
                    end = new(RepeatEndType.Count, Count: count);
                    break;
            }
        }
        return new(freq, interval, weekdays, monthday, Str(r, "mode") == "completion", end);
    }

    private static int WeekNo(DateOnly d) // weeks start on Monday
        => (int)Math.Floor((d.DayNumber - new DateOnly(1970, 1, 1).DayNumber + 3) / 7.0);

    private static DateOnly AddMonths(DateOnly d, int months, int dayOfMonth)
    {
        var first = new DateOnly(d.Year, d.Month, 1).AddMonths(months);
        return new(first.Year, first.Month, Math.Min(dayOfMonth, DateTime.DaysInMonth(first.Year, first.Month)));
    }

    /// First occurrence strictly after from. Month ends clamp without drifting, the day comes from the rule.
    public DateOnly Step(DateOnly from)
    {
        switch (Freq)
        {
            case "day": return from.AddDays(Interval);
            case "week":
                if (Weekdays is not { Count: > 0 }) return from.AddDays(7 * Interval);
                for (var i = 1; i <= 7 * Interval + 7; i++)
                {
                    var n = from.AddDays(i);
                    if (Weekdays.Contains(Day.Weekday(n)) && (WeekNo(n) - WeekNo(from)) % Interval == 0) return n;
                }
                return from.AddDays(7 * Interval);
            case "month": return AddMonths(from, Interval, Monthday ?? from.Day);
            default: return AddMonths(from, 12 * Interval, from.Day);
        }
    }

    /// What completing an occurrence does. "schedule" keeps the rhythm and skips occurrences already past,
    /// "completion" counts from today. Null when the series is over: then the task is completed for real.
    public (DateOnly Date, RepeatRule Rule)? Advance(DateOnly? due, DateOnly today)
    {
        var next = Step(CompletionMode ? today : due ?? today);
        if (!CompletionMode)
            for (var i = 0; next <= today && i < 1000; i++) next = Step(next);
        return Ending.Type switch
        {
            RepeatEndType.Date when next > Ending.Date => null,
            RepeatEndType.Count when Ending.Count <= 1 => null,
            RepeatEndType.Count => (next, this with { End = Ending with { Count = Ending.Count - 1 } }),
            _ => (next, this),
        };
    }

    /// The preset a rule shows as. A rule this client cannot read still counts as custom, so it is not shown as "Never".
    public static RepeatPreset PresetOf(RepeatRule? r, bool recurring)
    {
        if (r is null) return recurring ? RepeatPreset.Custom : RepeatPreset.None;
        if (r.Weekdays is { Count: > 0 }) return RepeatPreset.Custom;
        if (r.Freq == "week" && r.Interval == 2) return RepeatPreset.Biweek;
        if (r.Interval != 1) return RepeatPreset.Custom;
        return r.Freq switch { "day" => RepeatPreset.Day, "week" => RepeatPreset.Week, "month" => RepeatPreset.Month, _ => RepeatPreset.Year };
    }

    /// The rule for a chosen preset; keeps the completion mode and end of the current rule. Null for None.
    public static RepeatRule? From(RepeatPreset preset, RepeatRule? current, int dayOfMonth)
    {
        var mode = current?.CompletionMode ?? false;
        var end = current?.End;
        return preset switch
        {
            RepeatPreset.None => null,
            RepeatPreset.Custom => new RepeatRule(current?.Freq ?? "week", current?.Interval ?? 1, current?.Weekdays, current?.Monthday, mode, end).Normalized(),
            RepeatPreset.Biweek => new("week", 2, CompletionMode: mode, End: end),
            _ => new(preset.ToString().ToLowerInvariant(), Monthday: preset == RepeatPreset.Month ? dayOfMonth : null, CompletionMode: mode, End: end),
        };
    }

    /// Weekdays only for a weekly rule, the day of the month only for a monthly one.
    public RepeatRule Normalized() => this with
    {
        Weekdays = Freq == "week" && Weekdays is { Count: > 0 } ? Weekdays : null,
        Monthday = Freq == "month" ? Monthday : null,
    };
}
