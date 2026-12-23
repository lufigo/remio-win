using System.Security.Cryptography;
using Remio.Core.Net;
using Remio.Core.Sync;
using Remio.Core.Tasks;

namespace Remio_App.Services;

/// Attachment files on this computer: files/{id}/{name}. The record syncs like any other, the file follows.
public static class Files
{
    private static string Root => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "files");
    private static readonly SemaphoreSlim Uploading = new(1, 1);

    public static string PathOf(string id, string name)
    {
        // the name comes from other people: keep it inside its own folder
        var safe = new string(Path.GetFileName(name).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return Path.Combine(Root, Path.GetFileName(id), safe.Length > 0 ? safe : "file");
    }

    /// Copies the file in and returns the record to commit.
    public static async Task<Edit> AddAsync(string source, string taskId, string listId)
    {
        var id = Uuid7.New();
        var name = Path.GetFileName(source);
        if (name.Length > 255) name = name[^255..];
        var target = PathOf(id, name);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using (var from = File.OpenRead(source))
        await using (var to = File.Create(target))
            await from.CopyToAsync(to);
        await using var copy = File.OpenRead(target);
        var sha = Convert.ToHexString(await SHA256.HashDataAsync(copy)).ToLowerInvariant();
        return new Edit(Entities.Attachment, id, listId, new Dictionary<string, object?>
        {
            ["task_id"] = taskId, ["filename"] = name, ["mime"] = "application/octet-stream", ["size_bytes"] = copy.Length, ["sha256"] = sha,
        });
    }

    /// The local file, downloaded when this computer does not have it yet.
    public static async Task<string> FetchAsync(FileItem f, ApiClient api)
    {
        var path = PathOf(f.Id, f.Name);
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await api.DownloadAsync(f.Id, path);
        return path;
    }

    /// Sends the files whose records the server has but whose content it does not; a failure waits for the next sync.
    /// Returns the name of a file the server refused for good.
    public static async Task<string?> UploadAsync(Library lib, ApiClient api)
    {
        if (!await Uploading.WaitAsync(0)) return null;
        try
        {
            string? refused = null;
            foreach (var f in lib.Files.SelectMany(g => g).Where(f => !f.Uploaded))
            {
                var path = PathOf(f.Id, f.Name);
                if (!File.Exists(path)) continue;
                try { await api.UploadAsync(f.Id, path); }
                catch (ApiException e) when (e.Status is 413 or 422 or 507) { refused = f.Name; }
                catch (Exception e) when (e is ApiException or IOException or HttpRequestException) { }
            }
            return refused;
        }
        finally { Uploading.Release(); }
    }

    public static void Erase()
    {
        try { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
        catch (IOException) { /* a file is open: it stays until the next sign-out */ }
    }
}
