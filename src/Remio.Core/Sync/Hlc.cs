using System.Globalization;

namespace Remio.Core.Sync;

/// HLC "wallMs.counter.tag", ordered by (wall, counter, tag) like the server and the other clients (D-028).
public readonly record struct Hlc(long Wall, int Counter, string Tag)
{
    public static Hlc? Parse(string s)
    {
        var p = s.Split('.');
        if (p.Length != 3) return null;
        if (p[0].Length is < 1 or > 15 || !p[0].All(char.IsAsciiDigit)) return null;
        if (p[1].Length is < 1 or > 6 || !p[1].All(char.IsAsciiDigit)) return null;
        if (p[2].Length is < 1 or > 64 || !p[2].All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        return new Hlc(long.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture), p[2]);
    }

    /// Unparsable values sort lowest, so a corrupt value never wins over a valid one.
    public static int Compare(string a, string b) => (Parse(a), Parse(b)) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        ({ } x, { } y) => x.Wall != y.Wall ? x.Wall.CompareTo(y.Wall)
            : x.Counter != y.Counter ? x.Counter.CompareTo(y.Counter)
            : Math.Sign(string.CompareOrdinal(x.Tag, y.Tag)),
    };

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Wall}.{Counter:D4}.{Tag}");
}

/// Clock of one install. The tag is a random id, never the server's device id: every member of a shared list sees it.
public sealed class HlcClock(string tag, long wall = 0, int counter = 0, Func<long>? now = null)
{
    private readonly Func<long> _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private readonly Lock _lock = new();

    public long Wall { get; private set; } = wall;
    public int Counter { get; private set; } = counter;

    public string Tick()
    {
        lock (_lock)
        {
            var t = _now();
            if (t > Wall) { Wall = t; Counter = 0; } else Counter++;
            return new Hlc(Wall, Counter, tag).ToString();
        }
    }

    /// Moves past any HLC seen from the server, so our next change wins over what we already saw.
    public void Observe(string remote)
    {
        if (Hlc.Parse(remote) is not { } p) return;
        lock (_lock)
        {
            if (p.Wall > Wall || (p.Wall == Wall && p.Counter > Counter)) { Wall = p.Wall; Counter = p.Counter; }
        }
    }
}
