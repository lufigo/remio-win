using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Remio.Core.Net;

/// OIDC authorization code flow with PKCE (D-017).
public static class Pkce
{
    public static string Random(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));
    public static string Challenge(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}
