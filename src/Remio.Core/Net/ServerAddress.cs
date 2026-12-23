namespace Remio.Core.Net;

public enum AddressProblem { None, Empty, NotHttps, Invalid }

/// The address of a remio server as the user types it. Only HTTPS (D-022); plain HTTP only to this machine
/// and only in Debug builds, to test against a local server.
public static class ServerAddress
{
    public static (Uri? Url, AddressProblem Problem) Normalize(string input, bool allowLocalHttp = false)
    {
        var s = input.Trim().TrimEnd('/');
        if (s.Length == 0) return (null, AddressProblem.Empty);
        if (!s.Contains("://")) s = "https://" + s;
        if (s.Any(char.IsWhiteSpace) || !Uri.TryCreate(s, UriKind.Absolute, out var u)
            || u.Host.Length == 0 || u.Query.Length > 0 || u.Fragment.Length > 0 || u.UserInfo.Length > 0)
            return (null, AddressProblem.Invalid);
        if (u.Scheme == Uri.UriSchemeHttps) return (u, AddressProblem.None);
        if (u.Scheme != Uri.UriSchemeHttp) return (null, AddressProblem.Invalid);
        return allowLocalHttp && u.IsLoopback ? (u, AddressProblem.None) : (null, AddressProblem.NotHttps);
    }

    public static string Display(Uri url)
    {
        var s = url.ToString().TrimEnd('/');
        var i = s.IndexOf("://", StringComparison.Ordinal);
        return i < 0 ? s : s[(i + 3)..];
    }
}
