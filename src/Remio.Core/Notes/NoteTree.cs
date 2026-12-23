using System.Globalization;
using Remio.Core.Sync;

namespace Remio.Core.Notes;

public sealed record NoteListItem(string Id, string Title, string Preview, DateTimeOffset? ChangedAt, string? Location);

/// The date sections of a note list (design WinPoznamky: today, last 7 days, then months and years).
public enum NoteAge { Today, Week, Month, Year, Undated }

public sealed record NoteGroup(NoteAge Age, int Year, int Month);

/// The tree in the order the server's positions give it, as on the other clients.
public sealed class NoteTree
{
    public NotesTreeData Data { get; }
    public IReadOnlyList<NoteCollection> Collections { get; }
    private readonly ILookup<(string, string?), NoteNode> _kids;
    private readonly Dictionary<string, NoteNode> _byId;

    public NoteTree(NotesTreeData data)
    {
        Data = data;
        Collections = data.Collections.OrderBy(c => c.Position, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        _kids = data.Nodes.OrderBy(n => n.Position, StringComparer.Ordinal).ThenBy(n => n.Id, StringComparer.Ordinal)
            .ToLookup(n => (n.CollectionId, n.ParentId));
        _byId = data.Nodes.DistinctBy(n => n.Id).ToDictionary(n => n.Id);
    }

    public IEnumerable<NoteNode> Kids(string collection, string? parent) => _kids[(collection, parent)];
    public IEnumerable<NoteNode> Folders(string collection, string? parent) => Kids(collection, parent).Where(n => !n.IsNote);
    public NoteNode? Node(string? id) => id is not null && _byId.TryGetValue(id, out var n) ? n : null;
    public NoteCollection? Collection(string? id) => Collections.FirstOrDefault(c => c.Id == id);
    public SharedNote? Shared(string id) => Data.Shared?.FirstOrDefault(s => s.Id == id);

    /// The node itself, then its parents up to the collection.
    public IEnumerable<NoteNode> Ancestry(string id)
    {
        var node = Node(id);
        for (var i = 0; node is not null && i < 1000; i++, node = Node(node.ParentId)) yield return node;
    }

    public bool CanEdit(string nodeId) =>
        (Node(nodeId) is { } n ? Collection(n.CollectionId)?.Role : Shared(nodeId)?.Role) is "owner" or "editor";

    /// Notes of a collection or, with a folder, of everything under it; newest first.
    public List<NoteListItem> Notes(string collection, string? folder = null) =>
        Newest(Data.Nodes.Where(n => n.IsNote && !n.Template && n.CollectionId == collection && (folder is null || Ancestry(n.Id).Any(a => a.Id == folder)))
            .Select(n => new NoteListItem(n.Id, n.Title, Body(n.Preview, n.Title), Time(n.ChangedAt), n.ParentId == folder ? null : Node(n.ParentId)?.Title)));

    public List<NoteListItem> SharedNotes() =>
        Newest((Data.Shared ?? []).Select(s => new NoteListItem(s.Id, s.Title, Body(s.Preview, s.Title), Time(s.ChangedAt), s.SharedBy)));

    private static List<NoteListItem> Newest(IEnumerable<NoteListItem> items) =>
        items.OrderByDescending(i => i.ChangedAt ?? DateTimeOffset.MinValue).ThenByDescending(i => i.Id, StringComparer.Ordinal).ToList();

    public static DateTimeOffset? Time(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// The preview without the title: the server's starts with the first line, which is the title.
    public static string Body(string? preview, string title)
    {
        if (preview is null) return "";
        var t = title.Trim();
        if (t.Length == 0 || !preview.StartsWith(t, StringComparison.Ordinal)) return preview;
        var rest = preview[t.Length..];
        // "Planet" is not "Plan" and more
        return rest.Length == 0 || char.IsWhiteSpace(rest[0]) ? rest.Trim() : preview;
    }

    public static NoteGroup GroupOf(DateTimeOffset? changed, DateTime now)
    {
        if (changed is not { } at) return new(NoteAge.Undated, 0, 0);
        var day = at.ToLocalTime().Date;
        if (day >= now.Date) return new(NoteAge.Today, 0, 0);
        if ((now.Date - day).Days <= 7) return new(NoteAge.Week, 0, 0);
        return day.Year == now.Year ? new(NoteAge.Month, day.Year, day.Month) : new(NoteAge.Year, day.Year, 0);
    }

    public string PositionLast(string collection, string? parent) =>
        FractionalIndex.Between(Kids(collection, parent).LastOrDefault()?.Position, null);

    public string CollectionPositionLast() => FractionalIndex.Between(Collections.LastOrDefault()?.Position, null);
}
