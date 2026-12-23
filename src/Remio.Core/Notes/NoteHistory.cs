using System.Text.Json.Nodes;

namespace Remio.Core.Notes;

/// Undo and redo of what was done here. A step remembers the blocks it changed, as far down the tree as the change
/// goes, and takes them back only while they still read as it left them: what others wrote meanwhile stays.
public sealed class NoteHistory
{
    private sealed record Step(int[] Parent, int Index, List<YNode> Old, List<YNode> New, NoteCaret? Before, NoteCaret? After, string? Key, DateTime At);

    /// Letters typed within this time go back together.
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(1);
    private const int Most = 500;

    private readonly List<Step> _undo = [], _redo = [];

    /// Does an edit and remembers it. Steps with the same `key` in quick succession become one.
    public void Run(YDoc doc, Action edit, NoteCaret? before = null, Func<NoteCaret?>? after = null, string? key = null)
    {
        var old = doc.Read();
        edit();
        if (Changed(old, doc.Read(), []) is not var (parent, index, removed, inserted)) return;
        var step = new Step(parent, index, removed, inserted, before, after?.Invoke(), key, DateTime.UtcNow);
        _redo.Clear();
        if (key is not null && _undo.Count > 0 && _undo[^1] is { } last && last.Key == key && step.At - last.At < Together
            && last.Index == index && last.Parent.SequenceEqual(parent) && Same(last.New, removed))
        {
            _undo[^1] = last with { New = inserted, After = step.After, At = step.At };
            return;
        }
        _undo.Add(step);
        if (_undo.Count > Most) _undo.RemoveAt(0);
    }

    /// Where the caret goes, or null when there was nothing left to take back.
    public NoteCaret? Undo(YDoc doc) => Back(doc, _undo, _redo);
    public NoteCaret? Redo(YDoc doc) => Back(doc, _redo, _undo);

    private static NoteCaret? Back(YDoc doc, List<Step> from, List<Step> to)
    {
        // a step somebody else has written over is dropped
        while (from.Count > 0)
        {
            var step = from[^1];
            from.RemoveAt(from.Count - 1);
            var nodes = step.Parent.Length == 0 ? doc.Read() : NoteEditor.At(doc.Read(), step.Parent)?.Children;
            if (nodes is null) continue;
            if (Find(nodes, step.New, step.Index) is not { } index) continue;
            NoteEditor.Replace(doc, step.Parent, index, step.New.Count, [.. step.Old]);
            to.Add(step with { Index = index, Old = step.New, New = step.Old, Before = step.After, After = step.Before });
            return step.Before ?? NoteEditor.EnsureBlock(doc);
        }
        return null;
    }

    /// Where the blocks stand now: at their old place, or the nearest one.
    private static int? Find(IReadOnlyList<YNode> nodes, List<YNode> wanted, int near)
    {
        if (wanted.Count == 0) return Math.Min(near, nodes.Count);
        return Enumerable.Range(0, Math.Max(0, nodes.Count - wanted.Count + 1))
            .Where(i => Same(nodes.Skip(i).Take(wanted.Count).ToList(), wanted))
            .OrderBy(i => Math.Abs(i - near)).Select(i => (int?)i).FirstOrDefault();
    }

    private static (int[] Parent, int Index, List<YNode> Old, List<YNode> New)? Changed(IReadOnlyList<YNode> a, IReadOnlyList<YNode> b, int[] parent)
    {
        var start = 0;
        while (start < a.Count && start < b.Count && Same(a[start], b[start])) start++;
        var end = 0;
        while (end < a.Count - start && end < b.Count - start && Same(a[a.Count - 1 - end], b[b.Count - 1 - end])) end++;
        int removed = a.Count - start - end, added = b.Count - start - end;
        if (removed == 0 && added == 0) return null;
        if (removed == 1 && added == 1 && !a[start].IsText && a[start].Tag == b[start].Tag && JsonNode.DeepEquals(a[start].Attrs, b[start].Attrs)
            && Changed(a[start].Children, b[start].Children, [.. parent, start]) is { } deeper)
            return deeper;
        return (parent, start, a.Skip(start).Take(removed).ToList(), b.Skip(start).Take(added).ToList());
    }

    private static bool Same(IReadOnlyList<YNode> a, IReadOnlyList<YNode> b) => a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second));

    private static bool Same(YNode a, YNode b) =>
        a.Tag == b.Tag && JsonNode.DeepEquals(a.Attrs, b.Attrs) && Same(a.Children, b.Children)
        && a.Runs.Count == b.Runs.Count && a.Runs.Zip(b.Runs).All(p => p.First.Text == p.Second.Text && JsonNode.DeepEquals(p.First.Marks, p.Second.Marks));
}
