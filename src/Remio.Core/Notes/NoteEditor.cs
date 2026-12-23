using System.Text.Json.Nodes;

namespace Remio.Core.Notes;

/// Where the caret goes after an edit: the path of a text block and the offset in its text.
public sealed record NoteCaret(int[] Path, int Offset);

/// The edits of the block editor, written into the document in the shape the web editor (Tiptap) reads. A block is
/// addressed by its path of child indexes from the top; offsets are UTF-16, as .NET strings and Yjs count.
public static class NoteEditor
{
    private static bool IsTextBlock(string? tag) => tag is "paragraph" or "heading" or "codeBlock" or "detailsSummary";
    private static bool IsList(string? tag) => tag is "bulletList" or "orderedList" or "taskList";
    private static bool IsItem(string? tag) => tag is "listItem" or "taskItem";

    private static bool IsAtom(string? tag) => tag is "noteLink" or "mention" or "taskRef" or "emoji" or "hardBreak";

    /// A block of text, with or without note links, mentions and the other things that sit in a line as one piece.
    public static bool CanEdit(YNode block) => IsTextBlock(block.Tag) && block.Children.All(c => c.IsText || IsAtom(c.Tag));

    /// How a piece that sits in a line reads.
    public static string Label(YNode atom)
    {
        string Value(string key) => atom.Attrs[key]?.ToString() ?? "";
        return atom.Tag switch
        {
            "mention" => "@" + Value("name"),
            "emoji" => ":" + Value("name") + ":",
            "hardBreak" => "\n",
            _ => Value("title") is { Length: > 0 } title ? title : "…",
        };
    }

    private static int Length(YNode piece) => piece.IsText ? piece.Text.Length : Label(piece).Length;

    /// The line as the editor shows it: the text and the labels of what sits in it.
    public static string Flat(YNode block) => string.Concat(block.Children.Select(c => c.IsText ? c.Text : Label(c)));

    public static YNode? At(IReadOnlyList<YNode> nodes, int[] path)
    {
        YNode? node = null;
        foreach (var i in path)
        {
            if (i < 0 || i >= nodes.Count) return null;
            node = nodes[i];
            nodes = node.Children;
        }
        return node;
    }

    private static YNode Node(YDoc doc, int[] path) => At(doc.Read(), path) ?? throw new YDocException("no block at this path");

    /// The text blocks in reading order.
    public static List<(int[] Path, YNode Node)> TextBlocks(IReadOnlyList<YNode> nodes)
    {
        var found = new List<(int[], YNode)>();
        void Walk(IReadOnlyList<YNode> list, int[] parent)
        {
            for (var i = 0; i < list.Count; i++)
                if (IsTextBlock(list[i].Tag)) found.Add(([.. parent, i], list[i]));
                else if (!list[i].IsText) Walk(list[i].Children, [.. parent, i]);
        }
        Walk(nodes, []);
        return found;
    }

    /// The first line, which is also the note's title (D-065), cut to what the server takes.
    public static string Title(IReadOnlyList<YNode> nodes)
    {
        var text = TextBlocks(nodes).Select(b => Flat(b.Node).ReplaceLineEndings(" ").Trim()).FirstOrDefault(t => t.Length > 0) ?? "";
        return text.Length <= 500 ? text : text[..500];
    }

    private static Dictionary<string, object?> Values(JsonObject o) => o.ToDictionary(p => p.Key, p => (object?)p.Value?.DeepClone());

    /// Writes a copy of `node` as child `index` of `parent`; Yjs has no move, so blocks travel as copies.
    private static void Put(YDoc doc, int[] parent, int index, YNode node)
    {
        int[] path = [.. parent, index];
        if (node.IsText)
        {
            doc.InsertTextNode(parent, index);
            AddRuns(doc, path, 0, node.Runs);
            return;
        }
        doc.InsertElement(parent, index, node.Tag!, Values(node.Attrs));
        for (var i = 0; i < node.Children.Count; i++) Put(doc, path, i, node.Children[i]);
    }

    /// Appends runs with their marks. A run without marks after a marked one must not take its marks over.
    private static void AddRuns(YDoc doc, int[] text, int offset, IEnumerable<YRun> runs)
    {
        var active = new HashSet<string>();
        foreach (var run in runs)
        {
            if (run.Text.Length == 0) continue;
            var marks = Values(run.Marks);
            foreach (var name in active.Where(n => !marks.ContainsKey(n))) marks[name] = null;
            doc.InsertText(text, offset, run.Text, marks);
            active.UnionWith(run.Marks.Select(m => m.Key));
            offset += run.Text.Length;
        }
    }

    private static YNode Element(string tag, JsonObject? attrs, params YNode[] children) => new(tag, attrs ?? [], children, []);
    private static YNode Paragraph(IReadOnlyList<YNode> line) => Element("paragraph", null, [.. line]);
    private static YNode With(YNode node, IReadOnlyList<YNode> children) => node with { Children = children };

    /// Children `index`.. `index + len` of `parent` give way to `with`.
    internal static void Replace(YDoc doc, int[] parent, int index, int len, params YNode[] with)
    {
        // the new ones first: the fragment must never be empty in between
        for (var i = 0; i < with.Length; i++) Put(doc, parent, index + i, with[i]);
        if (len > 0) doc.RemoveChildren(parent, index + with.Length, len);
    }

    /// An empty note gets its first paragraph.
    public static NoteCaret EnsureBlock(YDoc doc)
    {
        var blocks = TextBlocks(doc.Read());
        if (blocks.Count > 0) return new(blocks[0].Path, 0);
        var count = doc.Read().Count;
        doc.InsertElement([], count, "paragraph");
        return new([count], 0);
    }

    /// Makes the line read `text`, changing only the part that differs so that marks around it stay. `caret` is where
    /// the caret stands after the change; it says which of equal letters were typed. A link or a mention goes whole.
    public static void SetText(YDoc doc, int[] path, string text, int? caret = null)
    {
        var old = Flat(Node(doc, path));
        if (old == text) return;
        var end = 0;
        var limit = Math.Min(old.Length, text.Length - Math.Clamp(caret ?? 0, 0, text.Length));
        while (end < limit && old[old.Length - 1 - end] == text[text.Length - 1 - end]) end++;
        var start = 0;
        while (start < old.Length - end && start < text.Length - end && old[start] == text[start]) start++;
        // never cut a surrogate pair in two
        if (start > 0 && char.IsHighSurrogate(old[start - 1])) start--;
        if (end > 0 && char.IsLowSurrogate(old[old.Length - end])) end--;
        ReplaceRange(doc, path, start, old.Length - start - end, text[start..(text.Length - end)]);
    }

    /// Takes `length` characters of the line from `start` away and puts `insert` there.
    public static void ReplaceRange(YDoc doc, int[] path, int start, int length, string insert)
    {
        var block = Node(doc, path);
        var stop = start + length;
        var at = 0;
        // a range that reaches into a link or a mention takes all of it; typing inside one goes after it
        foreach (var piece in block.Children)
        {
            var next = at + Length(piece);
            if (!piece.IsText)
            {
                if (length > 0 && start > at && start < next) start = at;
                if (length > 0 && stop > at && stop < next) stop = next;
                if (length == 0 && start > at && start < next) start = stop = next;
            }
            at = next;
        }
        for (int i = block.Children.Count - 1, to = at; i >= 0; i--)
        {
            var piece = block.Children[i];
            var from = to - Length(piece);
            int a = Math.Max(start, from), b = Math.Min(stop, to);
            if (b > a)
            {
                // no empty text is left between the pieces
                if (piece.IsText && (b - a < to - from || block.Children.Count == 1)) doc.RemoveText([.. path, i], a - from, b - a);
                else doc.RemoveChildren(path, i);
            }
            to = from;
        }
        if (insert.Length == 0) return;
        var now = Node(doc, path).Children;
        var position = 0;
        var child = 0;
        for (; child < now.Count; child++)
        {
            var next = position + Length(now[child]);
            // the text that ends here gives the new letters its marks
            if (now[child].IsText && start >= position && start <= next)
            {
                doc.InsertText([.. path, child], start - position, insert);
                return;
            }
            if (start < next || (start == position && !now[child].IsText)) break;
            position = next;
        }
        doc.InsertTextNode(path, child);
        doc.InsertText([.. path, child], 0, insert);
    }

    /// Puts a note link or a mention into the line in place of `length` characters from `start`, a space after it.
    public static NoteCaret InsertInline(YDoc doc, int[] path, int start, int length, string tag, IReadOnlyDictionary<string, object?> attrs)
    {
        if (length > 0) ReplaceRange(doc, path, start, length, "");
        var pieces = Node(doc, path).Children;
        var position = 0;
        var child = 0;
        for (; child < pieces.Count; child++)
        {
            var next = position + Length(pieces[child]);
            if (start <= position) break;
            if (start >= next) { position = next; continue; }
            // inside a text: its end moves into a text of its own behind the new piece
            var (_, after) = Cut([pieces[child]], start - position);
            doc.RemoveText([.. path, child], start - position, next - start);
            if (after.Count > 0) Put(doc, path, child + 1, after[0]);
            child++;
            break;
        }
        doc.InsertElement(path, child, tag, attrs);
        var at = Math.Min(start, pieces.Sum(Length));
        var end = at + Label(Node(doc, path).Children[child]).Length;
        ReplaceRange(doc, path, end, 0, " ");
        return new(path, end + 1);
    }

    /// A picture or a file gets a block of its own after the one the caret is in, and a line to go on in behind it.
    public static NoteCaret InsertBlock(YDoc doc, int[] path, string tag, IReadOnlyDictionary<string, object?> attrs)
    {
        var at = path.Length == 0 ? doc.Read().Count : path[0] + 1;
        doc.InsertElement([], at, tag, attrs);
        var next = At(doc.Read(), [at + 1]);
        if (next is null || !IsTextBlock(next.Tag)) doc.InsertElement([], at + 1, "paragraph");
        return new([at + 1], 0);
    }

    private static (List<YNode> Before, List<YNode> After) Cut(IReadOnlyList<YNode> line, int offset)
    {
        List<YNode> before = [], after = [];
        foreach (var piece in line)
        {
            var length = Length(piece);
            if (!piece.IsText) (offset > 0 ? before : after).Add(piece);
            else
            {
                List<YRun> left = [], right = [];
                var rest = offset;
                foreach (var run in piece.Runs)
                {
                    var take = Math.Clamp(rest, 0, run.Text.Length);
                    if (take > 0) left.Add(run with { Text = run.Text[..take] });
                    if (take < run.Text.Length) right.Add(run with { Text = run.Text[take..] });
                    rest -= run.Text.Length;
                }
                if (left.Count > 0) before.Add(piece with { Runs = left });
                if (right.Count > 0) after.Add(piece with { Runs = right });
            }
            offset -= length;
        }
        return (before, after);
    }

    /// The list item the block is the first line of, with its list.
    private static (int[] List, int Item, YNode ListNode)? ItemOf(IReadOnlyList<YNode> doc, int[] path)
    {
        if (path.Length < 3 || path[^1] != 0) return null;
        var list = At(doc, path[..^2]);
        return list is not null && IsList(list.Tag) && IsItem(list.Children[path[^2]].Tag) ? (path[..^2], path[^2], list) : null;
    }

    /// Enter: the block is cut at the caret.
    public static NoteCaret Split(YDoc doc, int[] path, int offset)
    {
        var all = doc.Read();
        var block = At(all, path) ?? throw new YDocException("no block at this path");
        if (block.Tag == "codeBlock")
        {
            SetText(doc, path, block.Text.Insert(offset, "\n"));
            return new(path, offset + 1);
        }
        var (_, after) = Cut(block.Children, offset);
        var length = Flat(block).Length;
        if (ItemOf(all, path) is var (list, item, listNode))
        {
            // Enter on an empty item ends the list
            if (length == 0 && listNode.Children[item].Children.Count == 1) return Lift(doc, list, item);
            ReplaceRange(doc, path, offset, length - offset, "");
            var tag = listNode.Children[item].Tag!;
            var attrs = tag == "taskItem" ? new JsonObject { ["checked"] = false } : null;
            Put(doc, list, item + 1, Element(tag, attrs, Paragraph(after)));
            return new([.. list, item + 1, 0], 0);
        }
        var parent = path[..^1];
        var index = path[^1];
        // Enter at the end of a heading goes on as text, in its middle both halves stay headings
        var next = block.Tag == "heading" && after.Count > 0 ? With(block, after) : Paragraph(after);
        ReplaceRange(doc, path, offset, length - offset, "");
        Put(doc, parent, index + 1, next);
        return new([.. parent, index + 1], 0);
    }

    /// The item leaves its list: what was before stays a list, the item's blocks stand on their own, the rest
    /// becomes a list again.
    private static NoteCaret Lift(YDoc doc, int[] list, int item)
    {
        var node = Node(doc, list);
        var parent = list[..^1];
        var index = list[^1];
        var parts = new List<YNode>();
        if (item > 0) parts.Add(With(node, node.Children.Take(item).ToList()));
        var first = index + parts.Count;
        parts.AddRange(node.Children[item].Children);
        if (item + 1 < node.Children.Count) parts.Add(With(node, node.Children.Skip(item + 1).ToList()));
        Replace(doc, parent, index, 1, [.. parts]);
        return new([.. parent, first], 0);
    }

    /// Backspace at the start of a block. Null when there is nothing to do.
    public static NoteCaret? Backspace(YDoc doc, int[] path)
    {
        var all = doc.Read();
        var block = At(all, path) ?? throw new YDocException("no block at this path");
        if (ItemOf(all, path) is var (list, item, _)) return Lift(doc, list, item);
        if (block.Tag == "heading")
        {
            Replace(doc, path[..^1], path[^1], 1, Paragraph(block.Children));
            return new(path, 0);
        }
        var blocks = TextBlocks(all);
        var at = blocks.FindIndex(b => b.Path.SequenceEqual(path));
        if (at <= 0) return null;
        var (before, previous) = blocks[at - 1];
        if (!CanEdit(previous) || !CanEdit(block)) return null;
        var caret = new NoteCaret(before, Flat(previous).Length);
        var sibling = before.Length == path.Length && before[..^1].SequenceEqual(path[..^1]) && before[^1] == path[^1] - 1;
        // text joins the line above only where the two stand next to each other; an empty line simply goes
        if (Flat(block).Length > 0)
        {
            var inList = path.Length == 1 && path[0] > 0 && IsList(all[path[0] - 1].Tag);
            if (!sibling && !inList) return null;
            Append(doc, before, block.Children);
        }
        if (path.Length == 1 || At(all, path[..^1])!.Children.Count > 1) doc.RemoveChildren(path[..^1], path[^1]);
        return caret;
    }

    /// Adds the pieces of another line to the end of this one.
    private static void Append(YDoc doc, int[] path, IReadOnlyList<YNode> pieces)
    {
        foreach (var piece in pieces)
        {
            var line = Node(doc, path).Children;
            if (piece.IsText && line.Count > 0 && line[^1].IsText)
                AddRuns(doc, [.. path, line.Count - 1], line[^1].Text.Length, Unmarked(line[^1], [.. piece.Runs]));
            else Put(doc, path, line.Count, piece);
        }
    }

    /// Appended text would take over the marks at the end of the line; runs without them say so.
    private static IEnumerable<YRun> Unmarked(YNode text, List<YRun> runs)
    {
        var ending = text.Runs.LastOrDefault()?.Marks;
        if (ending is null || ending.Count == 0 || runs.Count == 0) return runs;
        var marks = runs[0].Marks.DeepClone().AsObject();
        foreach (var name in ending.Select(m => m.Key))
            if (!marks.ContainsKey(name)) marks[name] = null;
        return [runs[0] with { Marks = marks }, .. runs.Skip(1)];
    }

    public static void Check(YDoc doc, int[] item, bool done) => doc.SetAttribute(item, "checked", done);

    /// "paragraph" or "heading" with its level. Lines inside lists stay as they are.
    public static NoteCaret SetKind(YDoc doc, int[] path, int level, int offset)
    {
        var all = doc.Read();
        var block = At(all, path) ?? throw new YDocException("no block at this path");
        if (ItemOf(all, path) is not null || !CanEdit(block)) return new(path, offset);
        var tag = level == 0 ? "paragraph" : "heading";
        var attrs = level == 0 ? [] : new JsonObject { ["level"] = level };
        Replace(doc, path[..^1], path[^1], 1, new YNode(tag, attrs, block.Children, []));
        return new(path, offset);
    }

    /// Turns a plain line or heading into a block of code, or a block of code back into a plain line.
    public static NoteCaret ToggleCode(YDoc doc, int[] path, int offset)
    {
        var all = doc.Read();
        var block = At(all, path) ?? throw new YDocException("no block at this path");
        if (ItemOf(all, path) is not null || !CanEdit(block)) return new(path, offset);
        var code = block.Tag != "codeBlock";
        // code holds text only: a mention or a link to a note would be lost
        if (code && block.Children.Any(c => !c.IsText)) return new(path, offset);
        var children = block.Children.Select(c => new YNode(c.Tag, c.Attrs, c.Children, c.Runs.Select(r => new YRun(r.Text, [])).ToArray())).ToArray();
        Replace(doc, path[..^1], path[^1], 1, new YNode(code ? "codeBlock" : "paragraph", [], children, []));
        return new(path, offset);
    }

    /// Puts a line of the page into a quote or a highlighted box, or takes the lines out of the one it is in.
    public static NoteCaret ToggleWrap(YDoc doc, int[] path, string tag, int offset)
    {
        var all = doc.Read();
        if (At(all, path) is not { } block) throw new YDocException("no block at this path");
        if (path.Length == 2 && all[path[0]] is var around && around.Tag == tag)
        {
            Replace(doc, [], path[0], 1, around.Children.ToArray());
            return new([path[0] + path[1]], offset);
        }
        if (path.Length != 1 || (block.Tag != "paragraph" && block.Tag != "heading")) return new(path, offset);
        Replace(doc, [], path[0], 1, Element(tag, tag == "callout" ? new JsonObject { ["kind"] = "info" } : null, block));
        return new([path[0], 0], offset);
    }

    /// Makes the line an item of a list of this kind, turns its list into that kind, or takes it out again.
    public static NoteCaret ToggleList(YDoc doc, int[] path, string listTag, int offset)
    {
        var all = doc.Read();
        var block = At(all, path) ?? throw new YDocException("no block at this path");
        var itemTag = listTag == "taskList" ? "taskItem" : "listItem";
        if (ItemOf(all, path) is var (list, item, node))
        {
            if (node.Tag == listTag) return Lift(doc, list, item) with { Offset = offset };
            var items = node.Children.Select(i => new YNode(itemTag, itemTag == "taskItem" ? new JsonObject { ["checked"] = false } : [], i.Children, [])).ToArray();
            Replace(doc, list[..^1], list[^1], 1, Element(listTag, null, items));
            return new(path, offset);
        }
        if (block.Tag != "paragraph" && block.Tag != "heading") return new(path, offset);
        var line = new YNode("paragraph", [], block.Children, []);
        var entry = Element(itemTag, itemTag == "taskItem" ? new JsonObject { ["checked"] = false } : null, line);
        Replace(doc, path[..^1], path[^1], 1, Element(listTag, null, entry));
        return new([.. path, 0, 0], offset);
    }

    /// Puts a mark (bold, italic, …) on the range, or takes it away when all of it has it already.
    public static void ToggleMark(YDoc doc, int[] path, int start, int length, string mark)
    {
        var block = Node(doc, path);
        if (length <= 0) return;
        var parts = new List<(int Piece, int From, int Length)>();
        var position = 0;
        var all = true;
        for (var i = 0; i < block.Children.Count; i++)
        {
            var piece = block.Children[i];
            var next = position + Length(piece);
            int a = Math.Max(start, position), b = Math.Min(start + length, next);
            if (piece.IsText && b > a)
            {
                parts.Add((i, a - position, b - a));
                var at = position;
                foreach (var run in piece.Runs)
                {
                    if (at < b && at + run.Text.Length > a && !run.Marks.ContainsKey(mark)) all = false;
                    at += run.Text.Length;
                }
            }
            position = next;
        }
        foreach (var part in parts)
            doc.Format([.. path, part.Piece], part.From, part.Length, new Dictionary<string, object?> { [mark] = all ? null : new JsonObject() });
    }

    // ---- across lines ----

    /// The selected text, one line of the note per line.
    public static string Text(IReadOnlyList<YNode> doc, NoteCaret from, NoteCaret to)
    {
        var blocks = TextBlocks(doc);
        int first = IndexOf(blocks, from.Path), last = IndexOf(blocks, to.Path);
        if (first < 0 || last < first) return "";
        return string.Join("\n", Enumerable.Range(first, last - first + 1).Select(i =>
        {
            var line = Flat(blocks[i].Node);
            var start = i == first ? Math.Min(from.Offset, line.Length) : 0;
            var end = i == last ? Math.Min(to.Offset, line.Length) : line.Length;
            return line[start..Math.Max(start, end)];
        }));
    }

    private static int IndexOf(List<(int[] Path, YNode Node)> blocks, int[] path) => blocks.FindIndex(b => b.Path.SequenceEqual(path));

    /// Removes everything from `from` to `to` (in reading order); what is left of the two ends becomes one line.
    public static NoteCaret DeleteRange(YDoc doc, NoteCaret from, NoteCaret to)
    {
        var all = doc.Read();
        var blocks = TextBlocks(all);
        int first = IndexOf(blocks, from.Path), last = IndexOf(blocks, to.Path);
        if (first < 0 || last < first) return from;
        var head = Flat(blocks[first].Node);
        if (first == last)
        {
            ReplaceRange(doc, from.Path, from.Offset, to.Offset - from.Offset, "");
            return from;
        }
        var (_, tail) = Cut(blocks[last].Node.Children, to.Offset);
        ReplaceRange(doc, from.Path, from.Offset, head.Length - from.Offset, "");
        int top = from.Path[0], bottom = to.Path[0];
        var wholeEnd = bottom != top;
        // from the end backwards, so that the paths before stay as they were
        for (var i = last; i > first; i--)
            if (wholeEnd && blocks[i].Path[0] == bottom) RemoveBlock(doc, blocks[i].Path);
        for (var i = (wholeEnd ? bottom : top) - 1; i > top; i--) doc.RemoveChildren([], i);
        for (var i = last; i > first; i--)
            if (blocks[i].Path[0] == top) RemoveBlock(doc, blocks[i].Path);
        Append(doc, from.Path, tail);
        return from;
    }

    /// Takes a line out, with the list or quote it leaves empty. A table keeps its cells.
    private static void RemoveBlock(YDoc doc, int[] path)
    {
        while (path.Length > 0)
        {
            var all = doc.Read();
            var parent = At(all, path[..^1]);
            var siblings = parent?.Children ?? all;
            var keep = parent is not null && (parent.Tag is "tableCell" or "tableHeader" || (IsItem(parent.Tag) && path[^1] == 0 && siblings.Count > 1));
            if (keep && (siblings.Count == 1 || IsItem(parent!.Tag)))
            {
                var length = Flat(siblings[path[^1]]).Length;
                ReplaceRange(doc, path, 0, length, "");
                return;
            }
            doc.RemoveChildren(path[..^1], path[^1]);
            if (siblings.Count > 1 || parent is null) return;
            path = path[..^1];
        }
    }

    // ---- tables ----

    private static YNode Cell(string tag) => Element(tag, null, Paragraph([]));
    private static int Columns(YNode table) => table.Children.Count == 0 ? 0 : table.Children.Max(r => r.Children.Count);

    public static void InsertRow(YDoc doc, int[] table, int at)
    {
        var columns = Columns(Node(doc, table));
        Put(doc, table, at, Element("tableRow", null, Enumerable.Range(0, columns).Select(_ => Cell("tableCell")).ToArray()));
    }

    public static void InsertColumn(YDoc doc, int[] table, int at)
    {
        var rows = Node(doc, table).Children;
        for (var r = 0; r < rows.Count; r++)
        {
            var header = rows[r].Children.Count > 0 && rows[r].Children.All(c => c.Tag == "tableHeader");
            Put(doc, [.. table, r], Math.Min(at, rows[r].Children.Count), Cell(header ? "tableHeader" : "tableCell"));
        }
    }

    public static void DeleteRow(YDoc doc, int[] table, int row)
    {
        if (Node(doc, table).Children.Count <= 1) DeleteTable(doc, table);
        else doc.RemoveChildren(table, row);
    }

    public static void DeleteColumn(YDoc doc, int[] table, int column)
    {
        var node = Node(doc, table);
        if (Columns(node) <= 1) { DeleteTable(doc, table); return; }
        for (var r = 0; r < node.Children.Count; r++)
            if (column < node.Children[r].Children.Count) doc.RemoveChildren([.. table, r], column);
    }

    /// The note never ends up without a line to type in.
    public static void DeleteTable(YDoc doc, int[] table)
    {
        var parent = table[..^1];
        var siblings = parent.Length == 0 ? doc.Read() : Node(doc, parent).Children;
        if (siblings.Count == 1) Replace(doc, parent, table[^1], 1, Paragraph([]));
        else doc.RemoveChildren(parent, table[^1]);
    }
}
