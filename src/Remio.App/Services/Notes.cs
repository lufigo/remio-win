using System.Text.Json;
using Microsoft.UI.Dispatching;
using Remio.Core.Net;
using Remio.Core.Notes;
using Windows.Storage;

namespace Remio_App.Services;

/// The notes tree of the signed-in user: the saved copy at once, then the server's. Writes need the server
/// (NOTES.md), so without it the tree can only be read.
public sealed class NotesStore
{
    public static NotesStore Current { get; } = new();

    public NoteTree? Tree { get; private set; }
    public NotesTrash Trash { get; private set; } = new([], []);

    /// Raised on any thread after Tree or Trash changed.
    public event Action? Changed;

    private static string Folder => Path.Combine(ApplicationData.Current.LocalFolder.Path, "notes");
    private static string TreeFile => Path.Combine(Folder, "tree.json");
    public static string DocumentFile(string id) => Path.Combine(Folder, id + ".bin");

    /// A picture or a file of a note on this computer, downloaded when it is not here yet. The id and the name come
    /// from whoever wrote the note: the id must be a real one, the name stays inside its folder.
    public static async Task<string?> FetchFileAsync(string id, string name)
    {
        if (!Guid.TryParse(id, out var guid) || Session.Current.Api is not { } api) return null;
        var safe = new string(Path.GetFileName(name).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        var path = Path.Combine(Folder, "files", guid.ToString("D"), safe.Length > 0 ? safe : "file");
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await api.DownloadNoteFileAsync(guid.ToString("D"), path);
        return path;
    }

    private sealed record Saved(NotesTreeData Tree, NotesTrash Trash);

    public void Load()
    {
        if (Tree is not null || !File.Exists(TreeFile)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(TreeFile))!;
            (Tree, Trash) = (new NoteTree(saved.Tree), saved.Trash);
        }
        catch (Exception e) when (e is JsonException or IOException) { /* the server's copy replaces it */ }
    }

    public async Task RefreshAsync()
    {
        if (Session.Current.Api is not { } api) return;
        try
        {
            var tree = await api.NotesTreeAsync();
            var trash = await api.NotesTrashAsync();
            var json = JsonSerializer.Serialize(new Saved(tree, trash));
            if (Tree is not null && json == JsonSerializer.Serialize(new Saved(Tree.Data, Trash))) return;
            (Tree, Trash) = (new NoteTree(tree), trash);
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(TreeFile, json);
            Changed?.Invoke();
        }
        catch (Exception e) when (e is ApiException or IOException) { /* offline: the saved copy stays */ }
    }

    /// A change on the server followed by a fresh tree; false when it did not go through.
    public async Task<bool> WriteAsync(Func<ApiClient, Task> write)
    {
        if (Session.Current.Api is not { } api) return false;
        var done = true;
        try { await write(api); }
        catch (ApiException) { done = false; }
        await RefreshAsync();
        return done;
    }

    public void Erase()
    {
        (Tree, Trash) = (null, new([], []));
        if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
    }
}

/// An open note: its document, the live connection and the copy on this device. Lives on the UI thread.
public sealed class NoteDocument
{
    private readonly YDoc _doc = new();
    private readonly NoteSocket _socket;
    private readonly HocuspocusSession _session;
    private readonly DispatcherQueueTimer _save;
    private readonly string _file;
    private bool _loaded, _closed;

    public string Id { get; }
    public HocuspocusSession Sync => _session;
    public YDoc Doc => _doc;

    /// The content is here, from this device or from the server; until then nothing may be typed.
    public bool Ready => _loaded || _session.State.Synced;
    public bool Edited { get; private set; }

    /// A change made here: saved and sent on at once.
    public void Edit(Action<YDoc> edit)
    {
        edit(_doc);
        Edited = true;
        _session.Flush();
    }

    private readonly NoteHistory _history = new();

    public void Edit(Action<YDoc> edit, NoteCaret? before, Func<NoteCaret?>? after, string? key) =>
        Edit(doc => _history.Run(doc, () => edit(doc), before, after, key));

    public NoteCaret? Undo() => Back(_history.Undo);
    public NoteCaret? Redo() => Back(_history.Redo);

    private NoteCaret? Back(Func<YDoc, NoteCaret?> step)
    {
        var caret = step(_doc);
        if (caret is null) return null;
        Edited = true;
        _session.Flush();
        return caret;
    }

    /// The content arrived or changed.
    public event Action? Changed;

    /// Others opened or left the note.
    public event Action? PeersChanged;

    public NoteDocument(string id, ApiClient api, NotePeer me, DispatcherQueue queue)
    {
        Id = id;
        _file = NotesStore.DocumentFile(id);
        _socket = new NoteSocket(api, work =>
        {
            var done = new TaskCompletionSource();
            if (!queue.TryEnqueue(() =>
            {
                // work queued for a note that has been closed meanwhile is dropped
                if (!_closed) work();
                done.SetResult();
            })) done.SetResult();
            return done.Task;
        });
        _session = new HocuspocusSession(id, _doc, me, _socket.Send);
        _save = queue.CreateTimer();
        _save.Interval = TimeSpan.FromSeconds(1);
        _save.IsRepeating = false;
        _save.Tick += (_, _) => Save();
        _session.Changed += document =>
        {
            if (!document)
            {
                PeersChanged?.Invoke();
                return;
            }
            _save.Start();
            Changed?.Invoke();
        };
    }

    public void Open()
    {
        try
        {
            if (File.Exists(_file) && File.ReadAllBytes(_file) is { Length: > 1 } saved)
            {
                _loaded = true;
                _session.Restore(saved[1..], saved[0] == 1);
            }
        }
        catch (Exception e) when (e is IOException or YDocException) { /* the server's copy replaces it */ }
        _socket.Start(_session);
    }

    /// The first byte says whether it holds edits the server has not acknowledged. Never an empty shell.
    private void Save()
    {
        if (!_loaded && !_session.State.Synced) return;
        _loaded = true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file, [(byte)(_session.State.Dirty ? 1 : 0), .. _doc.Diff()]);
        }
        catch (IOException) { }
    }

    public async Task CloseAsync()
    {
        _save.Stop();
        Save();
        _session.Close();
        _closed = true;
        await _socket.StopAsync();
        _doc.Dispose();
    }
}
