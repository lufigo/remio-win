namespace Remio.Core.Sync;

public static class Uuid7
{
    /// UUIDv7 (D-029), sortable by creation time.
    public static string New() => Guid.CreateVersion7().ToString("D");
}
