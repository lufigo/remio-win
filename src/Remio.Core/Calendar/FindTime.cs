namespace Remio.Core.Calendar;

/// "Find a time" (D-108): when everyone whose busy time is known is free. The same rules as the other clients.
public static class FindTime
{
    public static bool Free(IEnumerable<IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>> known, DateTimeOffset from, DateTimeOffset to) =>
        known.All(blocks => !blocks.Any(b => b.Start < to && b.End > from));

    private static int? Minutes(string s) => TimeOnly.TryParseExact(s, "HH:mm", out var t) ? t.Hour * 60 + t.Minute : null;

    /// The working ranges of a day in minutes; a missing day is a day off.
    private static IEnumerable<(int From, int To)> Ranges(IReadOnlyDictionary<string, List<List<string>>> hours, DateOnly day)
    {
        if (!hours.TryGetValue((((int)day.DayOfWeek + 6) % 7 + 1).ToString(), out var ranges)) yield break;
        foreach (var r in ranges)
            if (r.Count >= 2 && Minutes(r[0]) is { } a && Minutes(r[1]) is { } b && a < b) yield return (a, b);
    }

    /// Up to `max` starts in eight days from `from`, every half hour after `now`. With `workOnly` only inside the
    /// working hours (8:00–18:00 when they are not known), otherwise 8:00–20:00.
    public static List<DateTimeOffset> Suggestions(
        IReadOnlyList<IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>> known, DateOnly from, string zone, int durationMinutes,
        IReadOnlyDictionary<string, List<List<string>>>? hours, bool workOnly, DateTimeOffset now, int max = 3, int days = 8)
    {
        var result = new List<DateTimeOffset>();
        var length = TimeSpan.FromMinutes(durationMinutes);
        for (var i = 0; i < days; i++)
        {
            var day = from.AddDays(i);
            var ranges = !workOnly ? [(480, 1200)] : hours is not null ? Ranges(hours, day) : [(480, 1080)];
            foreach (var (a, b) in ranges)
            {
                var midnight = day.ToDateTime(TimeOnly.MinValue);
                var end = Wall.Instant(Wall.Format(midnight.AddMinutes(b), false), zone);
                for (var at = Wall.Instant(Wall.Format(midnight.AddMinutes(a), false), zone); at + length <= end; at = at.AddMinutes(30))
                {
                    if (at <= now || !Free(known, at, at + length)) continue;
                    result.Add(at);
                    if (result.Count >= max) return result;
                }
            }
        }
        return result;
    }
}
