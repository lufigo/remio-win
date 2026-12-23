using System.Text.Json;
using Microsoft.Data.Sqlite;
using Remio.Core.Net;
using Remio.Core.Sync;

namespace Remio.Core.Store;

/// The local database: synced records as the server sends them, the outbox of unsent changes and small key-value
/// state. The same shape as on Android and Apple. Calls are serialized; Changed fires after every write of records.
public sealed class LocalDatabase : IDisposable
{
    public static class Meta
    {
        public const string Cursor = "cursor", Hlc = "hlc", HlcTag = "hlc_tag", Modules = "modules";
    }

    private readonly SqliteConnection _db;
    private readonly Lock _lock = new();

    public event Action? Changed;

    public LocalDatabase(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Run(null, "PRAGMA journal_mode=WAL");
        Run(null, """
            CREATE TABLE IF NOT EXISTS records (entity TEXT NOT NULL, id TEXT NOT NULL, list_id TEXT, seq INTEGER NOT NULL DEFAULT 0,
                fields TEXT NOT NULL, deleted TEXT, restored TEXT, PRIMARY KEY (entity, id));
            CREATE INDEX IF NOT EXISTS records_list ON records (list_id);
            CREATE TABLE IF NOT EXISTS outbox (n INTEGER PRIMARY KEY AUTOINCREMENT, change_id TEXT NOT NULL UNIQUE, json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta (k TEXT PRIMARY KEY, v TEXT NOT NULL);
            """);
        using (var has = Command(null, "SELECT 1 FROM pragma_table_info('records') WHERE name = 'busy'"))
            if (has.ExecuteScalar() is null) Run(null, "ALTER TABLE records ADD COLUMN busy INTEGER NOT NULL DEFAULT 0");
    }

    public string? GetMeta(string key)
    {
        lock (_lock)
        {
            using var c = Command(null, "SELECT v FROM meta WHERE k = $p0", key);
            return c.ExecuteScalar() as string;
        }
    }

    public void SetMeta(string key, string value)
    {
        lock (_lock) SetMeta(null, key, value);
    }

    /// Local changes not yet taken by the server.
    public int Pending
    {
        get
        {
            lock (_lock)
            {
                using var c = Command(null, "SELECT COUNT(*) FROM outbox");
                return Convert.ToInt32(c.ExecuteScalar());
            }
        }
    }

    public List<Rec> Records(string? entity = null)
    {
        lock (_lock)
        {
            using var c = entity is null ? Command(null, "SELECT * FROM records") : Command(null, "SELECT * FROM records WHERE entity = $p0", entity);
            using var r = c.ExecuteReader();
            var list = new List<Rec>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }
    }

    public Rec? Record(string entity, string id)
    {
        lock (_lock) return Record(null, entity, id);
    }

    /// Stores local edits: queued, merged into the records, and the clock, in one transaction.
    public void Commit(IReadOnlyList<Change> changes, string clock)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            foreach (var ch in changes)
            {
                Run(t, "INSERT INTO outbox (change_id, json) VALUES ($p0, $p1)", ch.ChangeId, JsonSerializer.Serialize(ch));
                Put(t, Merge.Apply(Record(t, ch.Entity, ch.Id), ch.AsRec()));
            }
            SetMeta(t, Meta.Hlc, clock);
            t.Commit();
        }
        Changed?.Invoke();
    }

    public List<Change> Outbox(int limit)
    {
        lock (_lock)
        {
            using var c = Command(null, "SELECT json FROM outbox ORDER BY n LIMIT $p0", limit);
            using var r = c.ExecuteReader();
            var list = new List<Change>();
            while (r.Read()) list.Add(JsonSerializer.Deserialize<Change>(r.GetString(0))!);
            return list;
        }
    }

    public int OutboxCount()
    {
        lock (_lock)
        {
            using var c = Command(null, "SELECT COUNT(*) FROM outbox");
            return Convert.ToInt32(c.ExecuteScalar());
        }
    }

    /// Drops the sent changes, and records the server already has from another device (a duplicate completion).
    public void FinishPush(IEnumerable<string> sent, IEnumerable<(string Entity, string Id)> drop)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            foreach (var id in sent) Run(t, "DELETE FROM outbox WHERE change_id = $p0", id);
            foreach (var (e, id) in drop) Run(t, "DELETE FROM records WHERE entity = $p0 AND id = $p1", e, id);
            t.Commit();
        }
        Changed?.Invoke();
    }

    /// One pull page in one transaction, with its cursor. Records and list removals interleave by seq,
    /// so a re-added list is not wiped by an older removal.
    public void ApplyPage(PullResponse page, string clock)
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            var items = page.Records.Select(r => (r.Seq, Rec: (Rec?)r, Removed: (string?)null))
                .Concat(page.ListRemoved.Select(l => (l.Seq, Rec: (Rec?)null, Removed: (string?)l.ListId)))
                .Concat(page.CalendarRemoved.Select(c => (c.Seq, Rec: (Rec?)null, Removed: (string?)c.CalendarId)))
                .OrderBy(i => i.Seq);
            foreach (var i in items)
            {
                if (i.Rec is { } rec) rec.ListId ??= rec.CalendarId ?? (rec.Entity == Entities.Calendar ? rec.Id : null);
                if (i.Rec is { } incoming) Put(t, Merge.Apply(Record(t, incoming.Entity, incoming.Id), incoming));
                else Run(t, "DELETE FROM records WHERE list_id = $p0", i.Removed!);
            }
            SetMeta(t, Meta.Cursor, page.NextCursor.ToString());
            SetMeta(t, Meta.Hlc, clock);
            t.Commit();
        }
        Changed?.Invoke();
    }

    /// Forgets the records and the cursor, then lays still-queued edits back on top (D-037).
    public void ResetForResync()
    {
        lock (_lock)
        {
            using var t = _db.BeginTransaction();
            Run(t, "DELETE FROM records");
            SetMeta(t, Meta.Cursor, "0");
            var queued = new List<Change>();
            using (var c = Command(t, "SELECT json FROM outbox ORDER BY n"))
            using (var r = c.ExecuteReader())
                while (r.Read()) queued.Add(JsonSerializer.Deserialize<Change>(r.GetString(0))!);
            foreach (var ch in queued) Put(t, Merge.Apply(Record(t, ch.Entity, ch.Id), ch.AsRec()));
            t.Commit();
        }
        Changed?.Invoke();
    }

    /// Signing out forgets everything of the account, unsent changes too.
    public void EraseAll()
    {
        lock (_lock) Run(null, "DELETE FROM records; DELETE FROM outbox; DELETE FROM meta");
        Changed?.Invoke();
    }

    public void Dispose() => _db.Dispose();

    private SqliteCommand Command(SqliteTransaction? t, string sql, params object?[] args)
    {
        var c = _db.CreateCommand();
        c.Transaction = t;
        c.CommandText = sql;
        for (var i = 0; i < args.Length; i++) c.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return c;
    }

    private void Run(SqliteTransaction? t, string sql, params object?[] args)
    {
        using var c = Command(t, sql, args);
        c.ExecuteNonQuery();
    }

    private void SetMeta(SqliteTransaction? t, string key, string value) =>
        Run(t, "INSERT OR REPLACE INTO meta (k, v) VALUES ($p0, $p1)", key, value);

    private void Put(SqliteTransaction t, Rec r) =>
        Run(t, "INSERT OR REPLACE INTO records (entity, id, list_id, seq, fields, deleted, restored, busy) VALUES ($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",
            r.Entity, r.Id, r.ListId, r.Seq, JsonSerializer.Serialize(r.Fields), r.Deleted, r.Restored, r.Busy ? 1 : 0);

    private Rec? Record(SqliteTransaction? t, string entity, string id)
    {
        using var c = Command(t, "SELECT * FROM records WHERE entity = $p0 AND id = $p1", entity, id);
        using var r = c.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    private static Rec Read(SqliteDataReader r) => new()
    {
        Entity = r.GetString(0),
        Id = r.GetString(1),
        ListId = r.IsDBNull(2) ? null : r.GetString(2),
        Seq = r.GetInt64(3),
        Fields = JsonSerializer.Deserialize<Dictionary<string, Field>>(r.GetString(4))!,
        Deleted = r.IsDBNull(5) ? null : r.GetString(5),
        Restored = r.IsDBNull(6) ? null : r.GetString(6),
        Busy = r.GetInt64(7) != 0,
    };
}
