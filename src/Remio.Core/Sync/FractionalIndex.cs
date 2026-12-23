namespace Remio.Core.Sync;

/// Port of the "fractional-indexing" npm package (base62), used by every client for task order.
/// All clients must agree on every key; the tests run the shared vectors of remio-core.
public static class FractionalIndex
{
    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const char Zero = '0';
    private static readonly string Smallest = "A" + new string('0', 26);

    /// Order key between a and b (null = open end). Throws ArgumentException on invalid or unordered input.
    public static string Between(string? a, string? b)
    {
        if (a is not null) Validate(a);
        if (b is not null) Validate(b);
        if (a is not null && b is not null && !Less(a, b)) throw new ArgumentException($"{a} >= {b}");
        if (a is null)
        {
            if (b is null) return "a0";
            var ibb = IntegerPart(b);
            var fbb = b[ibb.Length..];
            if (ibb == Smallest) return ibb + Midpoint("", fbb);
            if (Less(ibb, b)) return ibb;
            return Decrement(ibb) ?? throw new ArgumentException("cannot decrement");
        }
        var ia = IntegerPart(a);
        var fa = a[ia.Length..];
        if (b is null) return Increment(ia) ?? ia + Midpoint(fa, null);
        var ib = IntegerPart(b);
        var fb = b[ib.Length..];
        if (ia == ib) return ia + Midpoint(fa, fb);
        var i = Increment(ia) ?? throw new ArgumentException("cannot increment");
        return Less(i, b) ? i : ia + Midpoint(fa, null);
    }

    private static bool Less(string a, string b) => string.CompareOrdinal(a, b) < 0;

    private static string Midpoint(string a, string? b)
    {
        if (b is not null && !Less(a, b)) throw new ArgumentException($"{a} >= {b}");
        if ((a.Length > 0 && a[^1] == Zero) || (b is { Length: > 0 } && b[^1] == Zero)) throw new ArgumentException("trailing zero");
        if (b is not null)
        {
            var n = 0;
            while (n < b.Length && (n < a.Length ? a[n] : Zero) == b[n]) n++;
            if (n > 0) return b[..n] + Midpoint(a[Math.Min(n, a.Length)..], b[n..]);
        }
        var da = a.Length == 0 ? 0 : Digits.IndexOf(a[0]);
        var db = b is null ? Digits.Length : Digits.IndexOf(b[0]);
        if (db - da > 1) return Digits[(int)Math.Round(0.5 * (da + db), MidpointRounding.AwayFromZero)].ToString();
        if (b is { Length: > 1 }) return b[..1];
        return Digits[da] + Midpoint(a.Length == 0 ? "" : a[1..], null);
    }

    private static int IntLength(char head) => head switch
    {
        >= 'a' and <= 'z' => head - 'a' + 2,
        >= 'A' and <= 'Z' => 'Z' - head + 2,
        _ => throw new ArgumentException($"invalid order key head: {head}"),
    };

    private static string IntegerPart(string key)
    {
        if (key.Length == 0) throw new ArgumentException("empty order key");
        var n = IntLength(key[0]);
        return n <= key.Length ? key[..n] : throw new ArgumentException($"invalid order key: {key}");
    }

    private static void Validate(string key)
    {
        if (key == Smallest) throw new ArgumentException($"invalid order key: {key}");
        var i = IntegerPart(key);
        if (key.Length > i.Length && key[^1] == Zero) throw new ArgumentException($"invalid order key: {key}");
    }

    private static string? Increment(string x)
    {
        var head = x[0];
        var digs = x[1..].ToList();
        var carry = true;
        for (var i = digs.Count - 1; carry && i >= 0; i--)
        {
            var d = Digits.IndexOf(digs[i]) + 1;
            if (d == Digits.Length) digs[i] = Zero;
            else { digs[i] = Digits[d]; carry = false; }
        }
        if (carry)
        {
            if (head == 'Z') return "a0";
            if (head == 'z') return null;
            head++;
            if (head > 'a') digs.Add(Zero); else digs.RemoveAt(digs.Count - 1);
        }
        return head + string.Concat(digs);
    }

    private static string? Decrement(string x)
    {
        var head = x[0];
        var digs = x[1..].ToList();
        var borrow = true;
        for (var i = digs.Count - 1; borrow && i >= 0; i--)
        {
            var d = Digits.IndexOf(digs[i]) - 1;
            if (d == -1) digs[i] = Digits[^1];
            else { digs[i] = Digits[d]; borrow = false; }
        }
        if (borrow)
        {
            if (head == 'a') return "Z" + Digits[^1];
            if (head == 'A') return null;
            head--;
            if (head < 'Z') digs.Add(Digits[^1]); else digs.RemoveAt(digs.Count - 1);
        }
        return head + string.Concat(digs);
    }
}
