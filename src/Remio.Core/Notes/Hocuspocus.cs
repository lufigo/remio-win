using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Remio.Core.Notes;

/// lib0 varint framing, the wire format of Yjs and Hocuspocus.
public sealed class Lib0Writer
{
    private readonly MemoryStream _data = new();

    public Lib0Writer UInt(long value)
    {
        var v = (ulong)value;
        while (v > 0x7f) { _data.WriteByte((byte)((v & 0x7f) | 0x80)); v >>= 7; }
        _data.WriteByte((byte)v);
        return this;
    }

    public Lib0Writer Bytes(byte[] b) { UInt(b.Length); _data.Write(b); return this; }
    public Lib0Writer String(string s) => Bytes(Encoding.UTF8.GetBytes(s));
    public byte[] ToArray() => _data.ToArray();
}

/// A short or malformed message throws FormatException instead of crashing.
public sealed class Lib0Reader(byte[] data)
{
    private int _i;

    private byte Byte() => _i < data.Length ? data[_i++] : throw new FormatException("short message");

    public long UInt()
    {
        long result = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            var x = Byte();
            result |= (long)(x & 0x7f) << shift;
            if (x < 0x80) return result;
        }
        throw new FormatException("number too long");
    }

    /// lib0 signed varint: bit 6 of the first byte is the sign.
    public long Int()
    {
        var x = Byte();
        long result = x & 0x3f;
        var negative = (x & 0x40) != 0;
        for (var shift = 6; (x & 0x80) != 0; shift += 7)
        {
            if (shift >= 63) throw new FormatException("number too long");
            x = Byte();
            result |= (long)(x & 0x7f) << shift;
        }
        return negative ? -result : result;
    }

    public byte[] Bytes()
    {
        var n = UInt();
        if (n < 0 || n > data.Length - _i) throw new FormatException("short message");
        var bytes = data.AsSpan(_i, (int)n).ToArray();
        _i += (int)n;
        return bytes;
    }

    public string String() => Encoding.UTF8.GetString(Bytes());
}

public sealed record NotePeer(string Name, string Color);

public sealed record NoteSyncState
{
    /// The server's state has arrived (sync step 2).
    public bool Synced { get; init; }
    /// Local changes are not acknowledged yet.
    public bool Saving { get; init; }
    /// Local edits may not be on the server yet, also offline: the device keeps such a note until it is clean.
    public bool Dirty { get; init; }
    /// The server's reason when it refused access; reconnecting is pointless then.
    public string? Denied { get; init; }
}

/// One note document over the Hocuspocus protocol (server/src/modules/notes/ws.ts), a port of the Apple and Android
/// sessions. Transport-free: bytes in through Receive, bytes out through `send`. Frame: varString document name,
/// varUint message type, payload. Use it from one thread.
public sealed class HocuspocusSession(string name, YDoc doc, NotePeer? me, Action<byte[]> send)
{
    private const int MsgSync = 0, MsgAwareness = 1, MsgAuth = 2, MsgQueryAwareness = 3, MsgClose = 7, MsgSyncStatus = 8, MsgPing = 9, MsgPong = 10;
    private const int SyncStep1 = 0, SyncStep2 = 1, SyncUpdate = 2, AuthToken = 0, AuthDenied = 1;
    private static readonly TimeSpan AwarenessTimeout = TimeSpan.FromSeconds(30);

    private readonly long _client = Random.Shared.Next(1, int.MaxValue);
    private readonly Dictionary<long, (NotePeer Peer, DateTime At)> _seen = [];
    private long _clock;
    private int _unsynced;
    private bool _open;

    public YDoc Doc => doc;
    public NoteSyncState State { get; private set; } = new();
    public IReadOnlyList<NotePeer> Peers { get; private set; } = [];

    /// The state or the peers changed; `document` says the content did (the view reads it again).
    public event Action<bool>? Changed;

    private void Set(NoteSyncState next, bool document = false)
    {
        if (next == State && !document) return;
        State = next;
        Changed?.Invoke(document);
    }

    private Lib0Writer Frame(int type) => new Lib0Writer().String(name).UInt(type);

    private void Publish() => Set(State with { Saving = _unsynced > 0, Dirty = State.Dirty && !(_open && State.Synced && _unsynced == 0) });

    /// Sends what was edited since the last call. Offline edits travel in the handshake instead.
    public void Flush()
    {
        var updates = doc.TakeUpdates();
        if (updates.Count == 0) return;
        Set(State with { Dirty = true }, document: true);
        if (!_open) return;
        foreach (var update in updates)
        {
            _unsynced++;
            send(Frame(MsgSync).UInt(SyncUpdate).Bytes(update).ToArray());
        }
        Publish();
    }

    /// Puts a state saved earlier into the document before connecting; `dirty` says whether it held edits the server
    /// never acknowledged.
    public void Restore(byte[] state, bool dirty)
    {
        doc.Apply(state);
        Set(State with { Dirty = dirty }, document: true);
    }

    /// The socket opened: authenticate (the server takes the identity from the HTTP upgrade) and start the sync.
    public void OnOpen()
    {
        _open = true;
        _unsynced = 1;
        Set(State with { Synced = false, Denied = null });
        Publish();
        send(Frame(MsgAuth).UInt(AuthToken).String("").ToArray());
        send(Frame(MsgSync).UInt(SyncStep1).Bytes(doc.StateVector()).ToArray());
        Announce();
    }

    private byte[] Awareness(string state) =>
        Frame(MsgAwareness).Bytes(new Lib0Writer().UInt(1).UInt(_client).UInt(++_clock).String(state).ToArray()).ToArray();

    private void Announce()
    {
        if (me is null || !_open) return;
        send(Awareness(new JsonObject { ["user"] = new JsonObject { ["name"] = me.Name, ["color"] = me.Color }, ["cursor"] = null }.ToJsonString()));
    }

    /// Every 15 s while connected: repeats our presence (peers drop it after 30 s of silence) and forgets quiet ones.
    public void Heartbeat()
    {
        Announce();
        var old = _seen.Where(p => DateTime.UtcNow - p.Value.At > AwarenessTimeout).Select(p => p.Key).ToList();
        if (old.Count == 0) return;
        foreach (var id in old) _seen.Remove(id);
        PublishPeers();
    }

    private void PublishPeers()
    {
        var peers = _seen.Values.Select(v => v.Peer).DistinctBy(p => p.Name).OrderBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        if (peers.SequenceEqual(Peers)) return;
        Peers = peers;
        Changed?.Invoke(false);
    }

    private void ReadAwareness(byte[] payload)
    {
        var r = new Lib0Reader(payload);
        for (var n = r.UInt(); n > 0; n--)
        {
            var id = r.UInt();
            r.UInt();
            var json = r.String();
            if (id == _client) continue;
            var user = (JsonNode.Parse(json) as JsonObject)?["user"] as JsonObject;
            if (user?["name"]?.GetValueKind() == JsonValueKind.String)
                _seen[id] = (new((string)user["name"]!, user["color"]?.GetValueKind() == JsonValueKind.String ? (string)user["color"]! : ""), DateTime.UtcNow);
            else _seen.Remove(id);
        }
        PublishPeers();
    }

    public void OnClosed()
    {
        _open = false;
        _unsynced = 0;
        _seen.Clear();
        PublishPeers();
        Set(State with { Synced = false, Saving = false });
    }

    /// The note is closed: tells the others at once.
    public void Close()
    {
        if (_open && me is not null) send(Awareness("null"));
        OnClosed();
    }

    public void Receive(byte[] message)
    {
        if (message is [MsgPing]) { send([MsgPong]); return; }
        try { Handle(message); }
        catch (Exception e) when (e is FormatException or JsonException or YDocException) { /* a malformed message is dropped */ }
    }

    private void Handle(byte[] message)
    {
        var r = new Lib0Reader(message);
        if (r.String().Split('\0')[0] != name) return;
        switch (r.UInt())
        {
            case MsgSync:
                switch (r.UInt())
                {
                    case SyncStep1:
                        send(Frame(MsgSync).UInt(SyncStep2).Bytes(doc.Diff(r.Bytes())).ToArray());
                        break;
                    case SyncStep2:
                        doc.Apply(r.Bytes());
                        Set(State with { Synced = true }, document: true);
                        Publish();
                        break;
                    case SyncUpdate:
                        doc.Apply(r.Bytes());
                        Set(State, document: true);
                        break;
                }
                break;
            case MsgAuth:
                var auth = r.UInt();
                if (auth == AuthDenied) Set(State with { Denied = r.String() });
                else if (auth == AuthToken) send(Frame(MsgAuth).UInt(AuthToken).String("").ToArray());
                break;
            case MsgSyncStatus:
                if (r.Int() == 1) _unsynced = Math.Max(0, _unsynced - 1);
                Publish();
                break;
            case MsgClose:
                Set(State with { Denied = r.String() });
                break;
            case MsgAwareness:
                ReadAwareness(r.Bytes());
                break;
            case MsgQueryAwareness:
                Announce();
                break;
        }
    }
}
