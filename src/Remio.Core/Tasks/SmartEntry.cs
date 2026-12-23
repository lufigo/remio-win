using System.Globalization;
using System.Text.RegularExpressions;

namespace Remio.Core.Tasks;

public sealed record SmartParsed
{
    public string Title { get; init; } = "";
    public int? Priority { get; init; }
    public DateOnly? RemindDate { get; init; }
    public string? RemindTime { get; init; }
    public RepeatRule? RepeatRule { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool IsEmpty => Priority is null && RemindDate is null && RemindTime is null && RepeatRule is null && Tags.Count == 0;
}

/// Smart entry (D-038, D-043): picks date, time, repeat, #tags and !priority out of a typed line, in Czech and English.
/// Anything it does not recognise stays in the title. Port of web/src/lib/smart.ts with its test cases.
public static class SmartEntry
{
    private static readonly (int, string)[] Weekdays =
    [
        (1, "pondělí|pondeli|monday|mon"), (2, "úterý|utery|tuesday|tue"), (3, "středa|středu|streda|stredu|wednesday|wed"),
        (4, "čtvrtek|ctvrtek|thursday|thu"), (5, "pátek|patek|friday|fri"), (6, "sobota|sobotu|saturday|sat"), (7, "neděle|nedeli|nedele|sunday|sun"),
    ];

    // order matters for the alternation: the same as the web's
    private static readonly (string Word, string Freq)[] Units =
    [
        ("den", "day"), ("dní", "day"), ("dny", "day"), ("dni", "day"), ("day", "day"), ("days", "day"),
        ("týden", "week"), ("týdny", "week"), ("týdnů", "week"), ("tyden", "week"), ("week", "week"), ("weeks", "week"),
        ("měsíc", "month"), ("měsíce", "month"), ("měsíců", "month"), ("mesic", "month"), ("month", "month"), ("months", "month"),
        ("rok", "year"), ("roky", "year"), ("let", "year"), ("roku", "year"), ("year", "year"), ("years", "year"),
    ];

    private static readonly (string, string)[] Fixed =
    [
        ("denně|dennĕ|daily", "day"), ("týdně|tydne|weekly", "week"), ("měsíčně|mesicne|monthly", "month"), ("ročně|rocne|yearly|annually", "year"),
    ];

    /// \b does not know diacritics, so words are delimited by letter and digit lookarounds.
    private static Regex Word(string src) => new($@"(?<![\p{{L}}\d])(?:{src})(?![\p{{L}}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static int Num(Group g, int fallback = 0) => int.TryParse(g.Value, CultureInfo.InvariantCulture, out var n) ? n : fallback;

    private static DateOnly? Date(int y, int m, int d) =>
        y is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;

    public static SmartParsed Parse(string input, DateOnly today)
    {
        var s = $" {input} ";
        var tags = new List<string>();
        int? priority = null;
        var kept = new List<string>(); // text that looked like a date or time but is not (31.2., "v 99") goes back where it was

        // removes the first match; a match ok refuses is parked and restored in the title
        Match? Take(Regex r, Func<Match, bool>? ok = null)
        {
            var m = r.Match(s);
            if (!m.Success) return null;
            var good = ok?.Invoke(m) ?? true;
            var mid = " ";
            if (!good) { kept.Add(m.Value); mid = $" \0{kept.Count - 1}\0 "; }
            s = s[..m.Index] + mid + s[(m.Index + m.Length)..];
            return good ? m : null;
        }

        var tag = new Regex(@"(?<=\s)#([\p{L}\d_-]{1,60})(?=\s)");
        while (tag.Match(s) is { Success: true } t)
        {
            var name = t.Groups[1].Value;
            if (!tags.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) tags.Add(name);
            s = s[..t.Index] + " " + s[(t.Index + t.Length)..];
        }
        if (Take(new(@"(?<=\s)(!{1,3})(?=\s)")) is { } p) priority = p.Groups[1].Length;

        // repeat
        var unitAlt = string.Join("|", Units.Select(u => u.Word));
        string? Unit(string w) => Units.FirstOrDefault(u => u.Word == w.ToLowerInvariant()).Freq;
        string? freq = null;
        var interval = 1;
        if (Take(Word($@"(?:každ[ýéá]|every)\s+(\d{{1,3}})\s*({unitAlt})")) is { } n1) { freq = Unit(n1.Groups[2].Value); interval = Num(n1.Groups[1], 1); }
        if (freq is null && Take(Word($@"(?:každ[ýéá]|every)\s+({unitAlt})")) is { } n2) freq = Unit(n2.Groups[1].Value);
        if (freq is null)
            foreach (var (src, f) in Fixed)
                if (Take(Word(src)) is not null) { freq = f; break; }

        // time: "v 12", "ve 12:30", "at 5pm", "12:30"
        bool OkTime(Match m) => Num(m.Groups[1]) <= 23 && Num(m.Groups[2]) <= 59;
        string? time = null;
        var tm = Take(Word(@"(?:v|ve|at|@)\s*(\d{1,2})(?::(\d{2}))?\s*(am|pm)?"), OkTime)
            ?? Take(new(@"(?<![\d:])(\d{1,2}):(\d{2})(?![\d:])"), OkTime);
        if (tm is not null)
        {
            var h = Num(tm.Groups[1]);
            var ap = tm.Groups.Count > 3 ? tm.Groups[3].Value.ToLowerInvariant() : "";
            if (ap == "pm" && h < 12) h += 12;
            else if (ap == "am" && h == 12) h = 0;
            time = $"{h:00}:{Num(tm.Groups[2]):00}";
        }

        // date
        DateOnly? date = null;
        if (Take(Word("pozítří|pozitri|day after tomorrow")) is not null) date = today.AddDays(2);
        if (date is null && Take(Word("zítra|zitra|tomorrow")) is not null) date = today.AddDays(1);
        if (date is null && Take(Word("dnes|dneska|today")) is not null) date = today;
        if (date is null && Take(Word(@"za\s+(\d{1,3})\s*(dní|dny|dni|den|týdny|týdnů|týden|tyden|in\s+\d+)|in\s+(\d{1,3})\s*(days?|weeks?)")) is { } rel)
        {
            var n = Num(rel.Groups[1].Success ? rel.Groups[1] : rel.Groups[3]);
            var u = (rel.Groups[2].Success ? rel.Groups[2] : rel.Groups[4]).Value.ToLowerInvariant();
            var weeks = u.StartsWith("týd", StringComparison.Ordinal) || u.StartsWith("tyd", StringComparison.Ordinal) || u.StartsWith("week", StringComparison.Ordinal);
            date = today.AddDays(weeks ? n * 7 : n);
        }
        if (date is null && Take(new(@"(?<![\d.])(\d{4})-(\d{2})-(\d{2})(?![\d])"), m => Day.Parse(m.Value) is not null) is { } iso)
            date = Day.Parse(iso.Value);
        if (date is null)
        {
            bool Real(Match m) => Date(m.Groups[3].Success ? Num(m.Groups[3]) : today.Year, Num(m.Groups[2]), Num(m.Groups[1])) is not null;
            if (Take(new(@"(?<![\d.])(\d{1,2})\.\s?(\d{1,2})\.(?:\s?(\d{4}))?(?![\d])"), Real) is { } dm)
            {
                int d = Num(dm.Groups[1]), mo = Num(dm.Groups[2]);
                if (dm.Groups[3].Success) date = Date(Num(dm.Groups[3]), mo, d);
                else
                {
                    var here = Date(today.Year, mo, d)!.Value;
                    // 29. 2. that has passed rolls into a year without it: the day after the 28th, as JavaScript dates do
                    date = here < today ? Date(today.Year + 1, mo, d) ?? Date(today.Year + 1, mo, d - 1)!.Value.AddDays(1) : here;
                }
            }
        }
        if (date is null)
            foreach (var (n, src) in Weekdays)
                if (Take(Word($@"(?:v|ve|o|on|next)\s+(?:{src})|(?:{src})")) is not null)
                {
                    date = today.AddDays((n - Day.Weekday(today) + 6) % 7 + 1); // strictly after today
                    break;
                }

        if ((freq is not null || time is not null) && date is null) date = today; // a reminder time or a repeat needs a date
        var rule = freq is null ? null : new RepeatRule(freq, interval, Monthday: freq == "month" ? date!.Value.Day : null);

        var title = s;
        for (var i = 0; i < kept.Count; i++) title = title.Replace($"\0{i}\0", kept[i]);
        title = Regex.Replace(Regex.Replace(title, @"\s+", " "), @"\s+([,.;:])", "$1").Trim();
        return new()
        {
            Title = title.Length == 0 ? input.Trim() : title,
            Priority = priority, RemindDate = date, RemindTime = time, RepeatRule = rule, Tags = tags,
        };
    }
}
