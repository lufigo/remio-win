using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Remio.Core.Notes;

public sealed class YDocException(string message) : Exception(message);

/// A node of the shared document: an element (tag, attributes, children) or a text node (formatted runs).
public sealed record YNode(string? Tag, JsonObject Attrs, IReadOnlyList<YNode> Children, IReadOnlyList<YRun> Runs)
{
    public bool IsText => Tag is null;

    /// The text of this node and everything under it.
    public string Text => IsText ? string.Concat(Runs.Select(r => r.Text)) : string.Concat(Children.Select(c => c.Text));
}

public sealed record YRun(string Text, JsonObject Marks);

/// A Yjs document held by the Rust core (native/, D-124). Not thread safe: use it from one thread.
public sealed class YDoc : IDisposable
{
    private const string Library = "remio_native";

    [DllImport(Library)] private static extern IntPtr remio_doc_new();
    [DllImport(Library)] private static extern void remio_doc_free(IntPtr doc);
    [DllImport(Library)] private static extern IntPtr remio_doc_call(IntPtr doc, byte[] op, nuint opLength, byte[] data, nuint dataLength, out nuint length);
    [DllImport(Library)] private static extern void remio_free(IntPtr reply, nuint length);

    private IntPtr _doc = remio_doc_new();

    /// The fragment the editors write into, as on the web.
    public const string Body = "default";

    private byte[] Call(object op, byte[]? data = null)
    {
        ObjectDisposedException.ThrowIf(_doc == IntPtr.Zero, this);
        var json = JsonSerializer.SerializeToUtf8Bytes(op);
        data ??= [];
        var reply = remio_doc_call(_doc, json, (nuint)json.Length, data, (nuint)data.Length, out var length);
        try
        {
            var bytes = new byte[(int)length];
            Marshal.Copy(reply, bytes, 0, bytes.Length);
            return bytes[0] == 0 ? bytes[1..] : throw new YDocException(Encoding.UTF8.GetString(bytes, 1, bytes.Length - 1));
        }
        finally { remio_free(reply, length); }
    }

    public void Apply(byte[] update) => Call(new { op = "apply" }, update);
    public byte[] StateVector() => Call(new { op = "stateVector" });
    /// What a peer with this state vector is missing; the whole document without one.
    public byte[] Diff(byte[]? stateVector = null) => Call(new { op = "diff" }, stateVector);

    /// The updates made by local edits since the last call, to be sent to the server.
    public List<byte[]> TakeUpdates()
    {
        var bytes = Call(new { op = "takeUpdates" });
        var updates = new List<byte[]>();
        for (var i = 0; i < bytes.Length;)
        {
            var n = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i));
            updates.Add(bytes[(i + 4)..(i + 4 + n)]);
            i += 4 + n;
        }
        return updates;
    }

    public List<YNode> Read(string name = Body) =>
        JsonNode.Parse(Call(new { op = "fragment", name }))!.AsArray().Select(n => Parse(n!.AsObject())).ToList();

    private static YNode Parse(JsonObject n)
    {
        if ((string?)n["t"] == "text")
            return new(null, [], [], n["runs"]!.AsArray()
                .Select(r => new YRun((string?)r!["text"] ?? "", r["attrs"]!.DeepClone().AsObject())).ToList());
        return new((string?)n["tag"] ?? "", n["attrs"]?.DeepClone().AsObject() ?? [],
            n["children"]!.AsArray().Select(c => Parse(c!.AsObject())).ToList(), []);
    }

    public JsonObject ReadMap(string name) => JsonNode.Parse(Call(new { op = "map", name }))!.AsObject();
    public void MapSet(string map, string key, object? value) => Call(new { op = "mapSet", name = map, key, value });
    public void MapRemove(string map, string key) => Call(new { op = "mapRemove", name = map, key });

    private static object[] Pairs(IReadOnlyDictionary<string, object?>? values) =>
        values?.Select(v => (object)new { key = v.Key, value = v.Value }).ToArray() ?? [];

    public void InsertElement(int[] path, int index, string tag, IReadOnlyDictionary<string, object?>? attrs = null) =>
        Call(new { op = "insertElement", name = Body, path, index, tag, attrs = Pairs(attrs) });

    public void InsertTextNode(int[] path, int index) => Call(new { op = "insertTextNode", name = Body, path, index });

    /// Offsets and lengths are in UTF-16 units, the same as .NET strings.
    public void InsertText(int[] path, int offset, string text, IReadOnlyDictionary<string, object?>? marks = null) =>
        Call(new { op = "textInsert", name = Body, path, offset, text, marks = Pairs(marks) });

    /// A null value takes the mark away.
    public void Format(int[] path, int offset, int len, IReadOnlyDictionary<string, object?> marks) =>
        Call(new { op = "textFormat", name = Body, path, offset, len, marks = Pairs(marks) });

    public void RemoveText(int[] path, int offset, int len) => Call(new { op = "textRemove", name = Body, path, offset, len });
    public void RemoveChildren(int[] path, int index, int len = 1) => Call(new { op = "removeChildren", name = Body, path, index, len });
    public void SetAttribute(int[] path, string key, object? value) => Call(new { op = "setAttribute", name = Body, path, key, value });

    public void Dispose()
    {
        if (_doc != IntPtr.Zero) remio_doc_free(_doc);
        _doc = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }

    ~YDoc()
    {
        if (_doc != IntPtr.Zero) remio_doc_free(_doc);
    }
}
