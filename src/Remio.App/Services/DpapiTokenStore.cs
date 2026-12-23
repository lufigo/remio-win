using System.Security.Cryptography;
using System.Text.Json;
using Remio.Core.Net;

namespace Remio_App.Services;

/// Tokens in one file encrypted by DPAPI for the current Windows user. Written to a temporary file first,
/// so a crash cannot leave a half-written pair.
public sealed class DpapiTokenStore(string path) : ITokenStore
{
    private readonly Lock _lock = new();

    public Tokens? Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<Tokens>(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
        }
    }

    public void Save(Tokens? tokens)
    {
        lock (_lock)
        {
            if (tokens is null) { File.Delete(path); return; }
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tokens), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }
}
