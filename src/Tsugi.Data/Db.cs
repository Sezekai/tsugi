using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tsugi.Core;

namespace Tsugi.Data;

/// <summary>One indexed search on one site: how far the index has got.</summary>
public sealed record IndexState(long Search, Site Site, string Query, long Newest, string? Cursor, bool Complete, DateTime? LastCheck, DateTime? LastFull, int? Total);

public sealed class QueueInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public bool Pinned { get; set; }
    public DateTime Created { get; set; }
    public int Count { get; set; }
    public int Done { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public long Bytes { get; set; }
}

public enum HistoryKind { Search = 0, SavedTag = 1, Viewed = 2, Download = 3, QueueDownload = 4, Favourite = 5, Queued = 6, Unfavourite = 7 }

/// <summary>One line of the History screen: a search, a saved tag opened, a picture viewed, a download, a favourite.</summary>
public sealed class HistoryEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public HistoryKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>What it's about, for finding repeats: the search text, the saved tag's id, the post's key.</summary>
    public string Key { get; set; } = "";
    public Post? Post { get; set; }
    /// <summary>Anything else: a file's path, a queue's name.</summary>
    public string Data { get; set; } = "";
}

public enum ItemState { Queued = 0, Done = 1, Failed = 2, Skipped = 3, Downloading = 4 }

public sealed class QueueItem
{
    public long Queue { get; set; }
    public string Key { get; set; } = "";
    public Post Post { get; set; } = new();
    public ItemState State { get; set; }
    public string Note { get; set; } = "";       // why it failed or was skipped
    public string Path { get; set; } = "";
    public DateTime Added { get; set; }
    /// <summary>Its place in a set downloaded in order (its file name starts with the number), or 0.</summary>
    public int Seq { get; set; }
    public int SeqWidth { get; set; } = 3;
}

/// <summary>
/// Tsugi's database (tsugi.db in the data folder): the post index, saved tags and categories, queues and their items, what's
/// been downloaded, files you already have, what you've seen, favourites waiting to be sent, and caches (tag types, Zerochan
/// dates). One connection, used under a lock; WAL so reads don't wait for writes.
/// </summary>
public sealed class Db : IDisposable
{
    // Each call opens its own pooled connection: with WAL, reads (the screen) never wait behind a long write (indexing,
    // downloads). Writes are serialised by one lock so they don't fight over SQLite's single writer.
    private readonly string _cs;
    private readonly object _write = new();
    public static readonly JsonSerializerOptions Json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new SharedStringsConverter() } };

    /// <summary>
    /// Posts already read, shared by every view and tab, so opening a view again (or reloading it after indexing) reads only what
    /// changed, and two views of the same posts don't hold two copies. Held weakly: posts no view shows any more are let go.
    /// </summary>
    private readonly Dictionary<(int site, long id), (long updated, WeakReference<Post> post)> _postCache = new();
    private readonly object _cacheLock = new();

    public Db(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Cache = SqliteCacheMode.Private, Pooling = true, DefaultTimeout = 60 }.ToString();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=OFF; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-65536;");
        Exec(@"
CREATE TABLE IF NOT EXISTS posts(site INTEGER, id INTEGER, md5 TEXT, json TEXT, updated INTEGER, PRIMARY KEY(site, id));
CREATE INDEX IF NOT EXISTS posts_md5 ON posts(md5);
CREATE INDEX IF NOT EXISTS posts_light ON posts(site, id, updated, md5);
CREATE TABLE IF NOT EXISTS searches(id INTEGER PRIMARY KEY AUTOINCREMENT, json TEXT);
CREATE TABLE IF NOT EXISTS categories(id INTEGER PRIMARY KEY AUTOINCREMENT, json TEXT);
CREATE TABLE IF NOT EXISTS search_posts(search INTEGER, site INTEGER, id INTEGER, added INTEGER, PRIMARY KEY(search, site, id));
CREATE INDEX IF NOT EXISTS search_posts_post ON search_posts(site, id);
CREATE TABLE IF NOT EXISTS index_state(search INTEGER, site INTEGER, query TEXT, newest INTEGER, cursor TEXT, complete INTEGER, last_check INTEGER, last_full INTEGER, total INTEGER, PRIMARY KEY(search, site, query));
CREATE TABLE IF NOT EXISTS seen(key TEXT PRIMARY KEY);
CREATE TABLE IF NOT EXISTS queues(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, folder TEXT, pinned INTEGER, created INTEGER);
CREATE TABLE IF NOT EXISTS queue_items(queue INTEGER, key TEXT, json TEXT, state INTEGER, note TEXT, path TEXT, added INTEGER, PRIMARY KEY(queue, key));
CREATE TABLE IF NOT EXISTS downloads(key TEXT PRIMARY KEY, md5 TEXT, path TEXT, at INTEGER);
CREATE INDEX IF NOT EXISTS downloads_md5 ON downloads(md5);
CREATE TABLE IF NOT EXISTS owned_dirs(path TEXT PRIMARY KEY, last_scan INTEGER);
CREATE TABLE IF NOT EXISTS owned_files(path TEXT PRIMARY KEY, size INTEGER, mtime INTEGER, md5 TEXT, site INTEGER, post INTEGER);
CREATE INDEX IF NOT EXISTS owned_md5 ON owned_files(md5);
CREATE INDEX IF NOT EXISTS owned_post ON owned_files(site, post);
CREATE TABLE IF NOT EXISTS favs(site INTEGER, id INTEGER, PRIMARY KEY(site, id));
CREATE TABLE IF NOT EXISTS fav_queue(site INTEGER, id INTEGER, state INTEGER, note TEXT, added INTEGER, PRIMARY KEY(site, id));
CREATE TABLE IF NOT EXISTS tag_kinds(site INTEGER, name TEXT, kind INTEGER, PRIMARY KEY(site, name));
CREATE TABLE IF NOT EXISTS zc_dates(id INTEGER PRIMARY KEY, at INTEGER);
CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY, v TEXT);
CREATE INDEX IF NOT EXISTS queue_items_state ON queue_items(queue, state, added);
CREATE TABLE IF NOT EXISTS history(id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER, kind INTEGER, title TEXT, detail TEXT, key TEXT, post TEXT, data TEXT);
CREATE INDEX IF NOT EXISTS history_at ON history(at);
CREATE INDEX IF NOT EXISTS history_key ON history(kind, key);
");
        // 1.2.2: a number for each queue item, for sets downloaded in order (001 …, 002 …)
        if (Scalar("SELECT COUNT(*) FROM pragma_table_info('queue_items') WHERE name='seq'", 0L) == 0) Exec("ALTER TABLE queue_items ADD COLUMN seq INTEGER DEFAULT 0");
    }

    public void Dispose() { lock (_write) SqliteConnection.ClearAllPools(); }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA synchronous=NORMAL; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-32768;";
        cmd.ExecuteNonQuery();
        return c;
    }

    private void Exec(string sql, params (string, object?)[] p)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    private T Scalar<T>(string sql, T fallback, params (string, object?)[] p)
    {
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            var o = cmd.ExecuteScalar();
            if (o is null || o is DBNull) return fallback;
            return (T)Convert.ChangeType(o, typeof(T));
        }
    }

    private List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] p)
    {
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            var l = new List<T>();
            while (r.Read()) l.Add(read(r));
            return l;
        }
    }

    /// <summary>Runs <paramref name="work"/> in one transaction (much faster for many writes).</summary>
    public void Batch(Action<SqliteConnection, SqliteTransaction> work)
    {
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            work(c, tx);
            tx.Commit();
        }
    }

    private static long Ticks(DateTime? d) => d?.ToUniversalTime().Ticks ?? 0;
    private static DateTime? FromTicks(long t) => t > 0 ? new DateTime(t, DateTimeKind.Utc) : null;

    // ---- meta ----
    public string? Meta(string key) => Rows("SELECT v FROM meta WHERE k=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();
    public void SetMeta(string key, string value) => Exec("INSERT OR REPLACE INTO meta(k, v) VALUES($k, $v)", ("$k", key), ("$v", value));

    // ---- posts ----

    public void SavePosts(IEnumerable<Post> posts)
    {
        long now = DateTime.UtcNow.Ticks;
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO posts(site, id, md5, json, updated) VALUES($s, $i, $m, $j, $u)";
            var s = cmd.Parameters.Add("$s", SqliteType.Integer); var i = cmd.Parameters.Add("$i", SqliteType.Integer);
            var m = cmd.Parameters.Add("$m", SqliteType.Text); var j = cmd.Parameters.Add("$j", SqliteType.Text); var u = cmd.Parameters.Add("$u", SqliteType.Integer);
            foreach (var p in posts)
            {
                s.Value = (int)p.Site; i.Value = p.Id; m.Value = p.Md5; j.Value = JsonSerializer.Serialize(p, Json); u.Value = now;
                cmd.ExecuteNonQuery();
            }
        });
    }

    public Post? GetPost(Site s, long id) => Rows("SELECT json FROM posts WHERE site=$s AND id=$i", r => JsonSerializer.Deserialize<Post>(r.GetString(0), Json)!, ("$s", (int)s), ("$i", id)).FirstOrDefault();

    public List<Post> PostsByMd5(string md5) => Rows("SELECT json FROM posts WHERE md5=$m", r => JsonSerializer.Deserialize<Post>(r.GetString(0), Json)!, ("$m", md5));

    // ---- saved tags ----

    public List<SavedSearch> Searches() => Rows("SELECT id, json FROM searches", r =>
    {
        var s = JsonSerializer.Deserialize<SavedSearch>(r.GetString(1), Json) ?? new SavedSearch();
        s.Id = r.GetInt64(0);
        return s;
    });

    public long SaveSearch(SavedSearch s)
    {
        string json = JsonSerializer.Serialize(s, Json);
        if (s.Id > 0) { Exec("UPDATE searches SET json=$j WHERE id=$i", ("$j", json), ("$i", s.Id)); return s.Id; }
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO searches(json) VALUES($j); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$j", json);
            s.Id = (long)cmd.ExecuteScalar()!;
            return s.Id;
        }
    }

    /// <summary>Forgets a saved tag and its part of the index. Posts other saved tags still use are kept.</summary>
    public void DeleteSearch(long id)
    {
        Exec("DELETE FROM searches WHERE id=$i", ("$i", id));
        Exec("DELETE FROM search_posts WHERE search=$i", ("$i", id));
        Exec("DELETE FROM index_state WHERE search=$i", ("$i", id));
        Exec("DELETE FROM posts WHERE NOT EXISTS (SELECT 1 FROM search_posts sp WHERE sp.site=posts.site AND sp.id=posts.id) AND NOT EXISTS (SELECT 1 FROM favs f WHERE f.site=posts.site AND f.id=posts.id)");
    }

    // ---- categories ----

    public List<Category> Categories() => Rows("SELECT id, json FROM categories", r =>
    {
        var c = JsonSerializer.Deserialize<Category>(r.GetString(1), Json) ?? new Category();
        c.Id = r.GetInt64(0);
        return c;
    }).OrderBy(c => c.Order).ThenBy(c => c.Name).ToList();

    public long SaveCategory(Category c)
    {
        string json = JsonSerializer.Serialize(c, Json);
        if (c.Id > 0) { Exec("UPDATE categories SET json=$j WHERE id=$i", ("$j", json), ("$i", c.Id)); return c.Id; }
        lock (_write)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO categories(json) VALUES($j); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$j", json);
            c.Id = (long)cmd.ExecuteScalar()!;
            return c.Id;
        }
    }

    public void DeleteCategory(long id) => Exec("DELETE FROM categories WHERE id=$i", ("$i", id));

    // ---- the index ----

    /// <summary>Adds posts to a saved tag's part of the index (and stores the posts).</summary>
    public int AddToSearch(long search, IReadOnlyCollection<Post> posts)
    {
        SavePosts(posts);
        int added = 0;
        long now = DateTime.UtcNow.Ticks;
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO search_posts(search, site, id, added) VALUES($q, $s, $i, $a)";
            var q = cmd.Parameters.Add("$q", SqliteType.Integer); var s = cmd.Parameters.Add("$s", SqliteType.Integer);
            var i = cmd.Parameters.Add("$i", SqliteType.Integer); var a = cmd.Parameters.Add("$a", SqliteType.Integer);
            foreach (var p in posts)
            {
                q.Value = search; s.Value = (int)p.Site; i.Value = p.Id; a.Value = now;
                added += cmd.ExecuteNonQuery();
            }
        });
        return added;
    }

    /// <summary>Every indexed post of the given saved tags, with which tags each came from. Posts already in memory (from another
    /// view, or this one before it was reloaded) are reused unless they've changed; the rest are read in parallel.</summary>
    public (List<Post> posts, Dictionary<string, List<long>> from, Dictionary<string, long> added) LoadSearches(IReadOnlyCollection<long> searches)
    {
        var posts = new List<Post>();
        var from = new Dictionary<string, List<long>>();
        var added = new Dictionary<string, long>();
        if (searches.Count == 0) return (posts, from, added);
        string ids = string.Join(",", searches.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var rows = new List<(int site, long id, long updated)>();
        var index = new Dictionary<(int, long), int>();
        var toRead = new List<(int row, int site, long id)>();
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            // which posts, which saved tags each is in, and when each was last changed (no post text yet)
            cmd.CommandText = $"SELECT sp.search, sp.site, sp.id, sp.added, p.updated FROM search_posts sp JOIN posts p ON p.site=sp.site AND p.id=sp.id WHERE sp.search IN ({ids})";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int site = r.GetInt32(1); long id = r.GetInt64(2);
                string key = PostKey.Of((Site)site, id);
                (from.TryGetValue(key, out var l) ? l : from[key] = new()).Add(r.GetInt64(0));
                long a = r.GetInt64(3);
                if (!added.TryGetValue(key, out long old) || a > old) added[key] = a;
                if (!index.ContainsKey((site, id))) { index[(site, id)] = rows.Count; rows.Add((site, id, r.IsDBNull(4) ? 0 : r.GetInt64(4))); }
            }
        }
        var result = new Post?[rows.Count];
        lock (_cacheLock)
            for (int i = 0; i < rows.Count; i++)
            {
                var (site, id, updated) = rows[i];
                if (_postCache.TryGetValue((site, id), out var c) && c.updated == updated && c.post.TryGetTarget(out var p)) result[i] = p;
                else toRead.Add((i, site, id));
            }
        if (toRead.Count > 0)
        {
            // the posts' text, read in one pass and turned into posts on every core a few thousand at a time (so the text of
            // every post is never in memory at once)
            var batch = new List<(int row, string json)>(4000);
            void Flush()
            {
                var b = batch.ToArray(); batch.Clear();
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, b.Length, 500), range =>
                {
                    for (int k = range.Item1; k < range.Item2; k++)
                        try { if (JsonSerializer.Deserialize<Post>(b[k].json, Json) is { } p) { p.Ext = SharedStringsConverter.Share(p.Ext); p.Uploader = SharedStringsConverter.Share(p.Uploader); result[b[k].row] = p; } } catch { }
                });
            }
            if (toRead.Count > rows.Count / 2)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"SELECT sp.site, sp.id, p.json FROM search_posts sp JOIN posts p ON p.site=sp.site AND p.id=sp.id WHERE sp.search IN ({ids})";
                using var r = cmd.ExecuteReader();
                var want = toRead.Select(t => (t.site, t.id)).ToHashSet();
                while (r.Read())
                {
                    var k = (r.GetInt32(0), r.GetInt64(1));
                    if (want.Remove(k) && index.TryGetValue(k, out int row)) { batch.Add((row, r.GetString(2))); if (batch.Count >= 4000) Flush(); }
                }
            }
            else
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT json FROM posts WHERE site=$s AND id=$i";
                var ps = cmd.Parameters.Add("$s", SqliteType.Integer); var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                foreach (var t in toRead) { ps.Value = t.site; pi.Value = t.id; if (cmd.ExecuteScalar() is string j) { batch.Add((t.row, j)); if (batch.Count >= 4000) Flush(); } }
            }
            Flush();
            lock (_cacheLock)
                foreach (var t in toRead)
                    if (result[t.row] is { } p) _postCache[(t.site, t.id)] = (rows[t.row].updated, new WeakReference<Post>(p));
        }
        foreach (var p in result) if (p is not null) posts.Add(p);
        return (posts, from, added);
    }

    /// <summary>Lets go of cache entries whose posts are gone (run now and then).</summary>
    public void TrimPostCache()
    {
        lock (_cacheLock)
        {
            var dead = _postCache.Where(kv => !kv.Value.post.TryGetTarget(out _)).Select(kv => kv.Key).ToList();
            foreach (var k in dead) _postCache.Remove(k);
        }
    }

    public int CountInSearch(long search) => Scalar("SELECT COUNT(*) FROM search_posts WHERE search=$q", 0, ("$q", search));

    public Dictionary<long, int> CountsBySearch() => Rows("SELECT search, COUNT(*) FROM search_posts GROUP BY search", r => (r.GetInt64(0), r.GetInt32(1))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>How many posts in each saved tag haven't been seen yet.</summary>
    public Dictionary<long, int> NewCounts()
    {
        // a post is seen when its picture (MD5) or the post itself was scrolled past
        return Rows(@"SELECT sp.search, COUNT(*) FROM search_posts sp JOIN posts p ON p.site=sp.site AND p.id=sp.id
                      WHERE NOT EXISTS (SELECT 1 FROM seen s WHERE s.key = CASE WHEN length(p.md5)=32 THEN 'm:'||p.md5 ELSE 'k:'||sp.site||':'||sp.id END)
                      GROUP BY sp.search", r => (r.GetInt64(0), r.GetInt32(1))).ToDictionary(x => x.Item1, x => x.Item2);
    }

    public List<IndexState> States(long search) => Rows("SELECT search, site, query, newest, cursor, complete, last_check, last_full, total FROM index_state WHERE search=$q", ReadState, ("$q", search));
    public List<IndexState> AllStates() => Rows("SELECT search, site, query, newest, cursor, complete, last_check, last_full, total FROM index_state", ReadState);

    private static IndexState ReadState(SqliteDataReader r) => new(r.GetInt64(0), (Site)r.GetInt32(1), r.GetString(2), r.IsDBNull(3) ? 0 : r.GetInt64(3),
        r.IsDBNull(4) ? null : r.GetString(4), !r.IsDBNull(5) && r.GetInt64(5) == 1, r.IsDBNull(6) ? null : FromTicks(r.GetInt64(6)),
        r.IsDBNull(7) ? null : FromTicks(r.GetInt64(7)), r.IsDBNull(8) ? null : r.GetInt32(8));

    public void SaveState(IndexState s) => Exec("INSERT OR REPLACE INTO index_state(search, site, query, newest, cursor, complete, last_check, last_full, total) VALUES($q, $s, $t, $n, $c, $d, $lc, $lf, $tot)",
        ("$q", s.Search), ("$s", (int)s.Site), ("$t", s.Query), ("$n", s.Newest), ("$c", s.Cursor), ("$d", s.Complete ? 1 : 0), ("$lc", Ticks(s.LastCheck)), ("$lf", Ticks(s.LastFull)), ("$tot", s.Total));

    /// <summary>Drops index records for a site query the saved tag no longer uses.</summary>
    public void PruneStates(long search, IEnumerable<(Site site, string query)> keep)
    {
        var k = keep.Select(x => $"{(int)x.site}\u0001{x.query}").ToHashSet();
        foreach (var st in States(search))
            if (!k.Contains($"{(int)st.Site}\u0001{st.Query}"))
            {
                Exec("DELETE FROM index_state WHERE search=$q AND site=$s AND query=$t", ("$q", search), ("$s", (int)st.Site), ("$t", st.Query));
                Exec("DELETE FROM search_posts WHERE search=$q AND site=$s", ("$q", search), ("$s", (int)st.Site));
            }
    }

    // ---- seen ----

    public HashSet<string> SeenKeys() => Rows("SELECT key FROM seen", r => r.GetString(0)).ToHashSet();

    public void MarkSeen(IEnumerable<string> keys)
    {
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO seen(key) VALUES($k)";
            var k = cmd.Parameters.Add("$k", SqliteType.Text);
            foreach (var key in keys) { k.Value = key; cmd.ExecuteNonQuery(); }
        });
    }

    public void ForgetSeen() => Exec("DELETE FROM seen");

    // ---- queues ----

    public List<QueueInfo> Queues() => Rows(@"SELECT q.id, q.name, q.folder, q.pinned, q.created,
            IFNULL(c.n, 0), IFNULL(c.done, 0), IFNULL(c.failed, 0), IFNULL(c.skipped, 0)
        FROM queues q LEFT JOIN (SELECT queue, COUNT(*) n, SUM(state=1) done, SUM(state=2) failed, SUM(state=3) skipped FROM queue_items GROUP BY queue) c ON c.queue=q.id", r => new QueueInfo
    {
        Id = r.GetInt64(0), Name = r.GetString(1), Folder = r.IsDBNull(2) ? "" : r.GetString(2), Pinned = r.GetInt64(3) == 1,
        Created = FromTicks(r.GetInt64(4)) ?? DateTime.UtcNow, Count = r.GetInt32(5), Done = r.GetInt32(6), Failed = r.GetInt32(7), Skipped = r.GetInt32(8),
    }).OrderByDescending(q => q.Pinned).ThenByDescending(q => q.Created).ToList();

    public long AddQueue(string name, string folder)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO queues(name, folder, pinned, created) VALUES($n, $f, 0, $c); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", name); cmd.Parameters.AddWithValue("$f", folder); cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.Ticks);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void UpdateQueue(long id, string name, string folder, bool pinned) => Exec("UPDATE queues SET name=$n, folder=$f, pinned=$p WHERE id=$i", ("$n", name), ("$f", folder), ("$p", pinned ? 1 : 0), ("$i", id));
    public void DeleteQueue(long id) { Exec("DELETE FROM queues WHERE id=$i", ("$i", id)); Exec("DELETE FROM queue_items WHERE queue=$i", ("$i", id)); }

    /// <summary>Adds posts to a queue. Returns how many were new to it (posts already there are skipped).</summary>
    public int AddToQueue(long queue, IEnumerable<Post> posts, bool numbered = false)
    {
        int added = 0;
        long now = DateTime.UtcNow.Ticks;
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO queue_items(queue, key, json, state, note, path, added, seq) VALUES($q, $k, $j, 0, '', '', $a, $n)";
            var q = cmd.Parameters.Add("$q", SqliteType.Integer); var k = cmd.Parameters.Add("$k", SqliteType.Text);
            var j = cmd.Parameters.Add("$j", SqliteType.Text); var a = cmd.Parameters.Add("$a", SqliteType.Integer); var n = cmd.Parameters.Add("$n", SqliteType.Integer);
            int seq = 0;
            foreach (var p in posts)
            {
                q.Value = queue; k.Value = p.Key; j.Value = JsonSerializer.Serialize(p, Json); a.Value = now++; n.Value = numbered ? ++seq : 0;
                added += cmd.ExecuteNonQuery();
            }
        });
        return added;
    }

    public List<QueueItem> QueueItems(long queue) => Rows("SELECT queue, key, json, state, note, path, added FROM queue_items WHERE queue=$q ORDER BY added", r => new QueueItem
    {
        Queue = r.GetInt64(0), Key = r.GetString(1), Post = JsonSerializer.Deserialize<Post>(r.GetString(2), Json)!, State = (ItemState)r.GetInt32(3),
        Note = r.IsDBNull(4) ? "" : r.GetString(4), Path = r.IsDBNull(5) ? "" : r.GetString(5), Added = FromTicks(r.GetInt64(6)) ?? DateTime.UtcNow,
    }, ("$q", queue));

    public void SetItem(long queue, string key, ItemState state, string note, string path = "", Post? post = null)
    {
        if (post is not null) Exec("UPDATE queue_items SET state=$s, note=$n, path=$p, json=$j WHERE queue=$q AND key=$k", ("$s", (int)state), ("$n", note), ("$p", path), ("$j", JsonSerializer.Serialize(post, Json)), ("$q", queue), ("$k", key));
        else Exec("UPDATE queue_items SET state=$s, note=$n, path=$p WHERE queue=$q AND key=$k", ("$s", (int)state), ("$n", note), ("$p", path), ("$q", queue), ("$k", key));
    }

    public void RemoveItems(long queue, IEnumerable<string> keys)
    {
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM queue_items WHERE queue=$q AND key=$k";
            var q = cmd.Parameters.Add("$q", SqliteType.Integer); var k = cmd.Parameters.Add("$k", SqliteType.Text);
            foreach (var key in keys) { q.Value = queue; k.Value = key; cmd.ExecuteNonQuery(); }
        });
    }

    public void ResetDownloading() => Exec("UPDATE queue_items SET state=0, note='' WHERE state=4");
    public void RemoveFinished(long queue) => Exec("DELETE FROM queue_items WHERE queue=$q AND state IN (1, 3)", ("$q", queue));
    public void RetryFailed(long queue) => Exec("UPDATE queue_items SET state=0, note='' WHERE queue=$q AND state IN (2, 4)", ("$q", queue));

    /// <summary>Every post key in any queue (to mark tiles).</summary>
    /// <summary>The queues a post is in (any state), with its state there.</summary>
    public List<(long queue, string name, ItemState state)> QueuesOf(IEnumerable<string> keys)
    {
        var l = keys.Distinct().ToList();
        if (l.Count == 0) return new();
        var res = new List<(long, string, ItemState)>();
        foreach (var k in l)
            res.AddRange(Rows("SELECT q.id, q.name, i.state FROM queue_items i JOIN queues q ON q.id=i.queue WHERE i.key=$k", r => (r.GetInt64(0), r.GetString(1), (ItemState)r.GetInt32(2)), ("$k", k)));
        return res.GroupBy(x => x.Item1).Select(g => g.First()).ToList();
    }

    public HashSet<string> QueuedKeys() => Rows("SELECT DISTINCT key FROM queue_items WHERE state IN (0, 2, 4)", r => r.GetString(0)).ToHashSet();

    // ---- downloads and files you already have ----

    public void AddDownload(Post p, string path) => Exec("INSERT OR REPLACE INTO downloads(key, md5, path, at) VALUES($k, $m, $p, $a)", ("$k", p.Key), ("$m", p.Md5), ("$p", path), ("$a", DateTime.UtcNow.Ticks));
    public (HashSet<string> keys, HashSet<string> md5s) Downloaded()
    {
        var rows = Rows("SELECT key, md5 FROM downloads", r => (r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));
        return (rows.Select(x => x.Item1).ToHashSet(), rows.Select(x => x.Item2).Where(m => m.Length > 0).ToHashSet());
    }
    public int DownloadCount() => Scalar("SELECT COUNT(*) FROM downloads", 0);

    /// <summary>Where Tsugi saved this post (or the same picture from another site), if it did.</summary>
    public string? DownloadPath(Post p) =>
        Rows("SELECT path FROM downloads WHERE key=$k OR (length($m)=32 AND md5=$m) LIMIT 1", r => r.GetString(0), ("$k", p.Key), ("$m", p.Md5)).FirstOrDefault();

    public List<string> OwnedDirs() => Rows("SELECT path FROM owned_dirs", r => r.GetString(0));
    public void AddOwnedDir(string path) => Exec("INSERT OR IGNORE INTO owned_dirs(path, last_scan) VALUES($p, 0)", ("$p", path));
    public void RemoveOwnedDir(string path)
    {
        Exec("DELETE FROM owned_dirs WHERE path=$p", ("$p", path));
        string prefix = path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        Exec("DELETE FROM owned_files WHERE path LIKE $p ESCAPE '\\'", ("$p", prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
    }

    public Dictionary<string, (long size, long mtime)> OwnedFilesUnder(string dir)
    {
        string prefix = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return Rows("SELECT path, size, mtime FROM owned_files WHERE path LIKE $p ESCAPE '\\'", r => (r.GetString(0), r.GetInt64(1), r.GetInt64(2)),
            ("$p", prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%")).ToDictionary(x => x.Item1, x => (x.Item2, x.Item3), StringComparer.OrdinalIgnoreCase);
    }

    public void SaveOwned(IEnumerable<(string path, long size, long mtime, string md5, Site? site, long post)> files)
    {
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO owned_files(path, size, mtime, md5, site, post) VALUES($p, $s, $m, $h, $si, $po)";
            var p = cmd.Parameters.Add("$p", SqliteType.Text); var s = cmd.Parameters.Add("$s", SqliteType.Integer); var m = cmd.Parameters.Add("$m", SqliteType.Integer);
            var h = cmd.Parameters.Add("$h", SqliteType.Text); var si = cmd.Parameters.Add("$si", SqliteType.Integer); var po = cmd.Parameters.Add("$po", SqliteType.Integer);
            foreach (var f in files)
            {
                p.Value = f.path; s.Value = f.size; m.Value = f.mtime; h.Value = f.md5; si.Value = f.site is { } x ? (int)x : -1; po.Value = f.post;
                cmd.ExecuteNonQuery();
            }
        });
    }

    public void RemoveOwned(IEnumerable<string> paths)
    {
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM owned_files WHERE path=$p";
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            foreach (var x in paths) { p.Value = x; cmd.ExecuteNonQuery(); }
        });
    }

    /// <summary>What you already have: by MD5, and by site post number (Zerochan and yande.re names).</summary>
    public (Dictionary<string, string> byMd5, Dictionary<string, string> byPost) Owned()
    {
        var md5 = new Dictionary<string, string>();
        var post = new Dictionary<string, string>();
        foreach (var (path, h, site, id) in Rows("SELECT path, md5, site, post FROM owned_files", r => (r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2), r.GetInt64(3))))
        {
            if (h.Length == 32) md5.TryAdd(h, path);
            if (site >= 0) post.TryAdd(PostKey.Of((Site)site, id), path);
        }
        return (md5, post);
    }

    public int OwnedCount() => Scalar("SELECT COUNT(*) FROM owned_files", 0);

    // ---- favourites ----

    public HashSet<string> FavKeys() => Rows("SELECT site, id FROM favs", r => PostKey.Of((Site)r.GetInt32(0), r.GetInt64(1))).ToHashSet();
    public void AddFavs(IEnumerable<Post> posts)
    {
        var l = posts.ToList();
        SavePosts(l);
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR IGNORE INTO favs(site, id) VALUES($s, $i)";
            var s = cmd.Parameters.Add("$s", SqliteType.Integer); var i = cmd.Parameters.Add("$i", SqliteType.Integer);
            foreach (var p in l) { s.Value = (int)p.Site; i.Value = p.Id; cmd.ExecuteNonQuery(); }
        });
    }
    public void RemoveFavs(IEnumerable<Post> posts)
    {
        var l = posts.ToList();
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM favs WHERE site=$s AND id=$i";
            var s = cmd.Parameters.Add("$s", SqliteType.Integer); var i = cmd.Parameters.Add("$i", SqliteType.Integer);
            foreach (var p in l) { s.Value = (int)p.Site; i.Value = p.Id; cmd.ExecuteNonQuery(); }
        });
    }
    public List<Post> FavPosts(Site? site = null) => Rows("SELECT p.json FROM favs f JOIN posts p ON p.site=f.site AND p.id=f.id" + (site is null ? "" : " WHERE f.site=" + (int)site.Value),
        r => JsonSerializer.Deserialize<Post>(r.GetString(0), Json)!);

    // ---- caches ----

    public void SaveTagKinds(Site site, IEnumerable<(string, TagKind)> kinds)
    {
        Batch((c, tx) =>
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO tag_kinds(site, name, kind) VALUES($s, $n, $k)";
            var s = cmd.Parameters.Add("$s", SqliteType.Integer); var n = cmd.Parameters.Add("$n", SqliteType.Text); var k = cmd.Parameters.Add("$k", SqliteType.Integer);
            foreach (var (name, kind) in kinds) { s.Value = (int)site; n.Value = name; k.Value = (int)kind; cmd.ExecuteNonQuery(); }
        });
    }
    public List<(string, TagKind)> TagKinds(Site site) => Rows("SELECT name, kind FROM tag_kinds WHERE site=$s", r => (r.GetString(0), (TagKind)r.GetInt32(1)), ("$s", (int)site));

    public void SaveZerochanDate(long id, DateTime when) => Exec("INSERT OR REPLACE INTO zc_dates(id, at) VALUES($i, $a)", ("$i", id), ("$a", when.Ticks));
    public List<(long, DateTime)> ZerochanDatesKnown() => Rows("SELECT id, at FROM zc_dates", r => (r.GetInt64(0), new DateTime(r.GetInt64(1), DateTimeKind.Utc)));

    // ---- sizes and resets ----

    public void ForgetIndex() { Exec("DELETE FROM search_posts"); Exec("DELETE FROM index_state"); Exec("DELETE FROM posts WHERE NOT EXISTS (SELECT 1 FROM favs f WHERE f.site=posts.site AND f.id=posts.id)"); Exec("VACUUM"); }
    public void ForgetOwned() { Exec("DELETE FROM owned_files"); }
    public void ForgetDownloads() { Exec("DELETE FROM downloads"); }

    // ---- the downloader's next items (only the ones waiting, oldest first) ----

    public List<QueueItem> NextQueued(long queue, int limit)
    {
        long most = Scalar("SELECT IFNULL(MAX(seq),0) FROM queue_items WHERE queue=$q", 0L, ("$q", queue));
        return Rows("SELECT queue, key, json, state, note, path, added, IFNULL(seq,0) FROM queue_items WHERE queue=$q AND state=0 ORDER BY added LIMIT $l", r => new QueueItem
        {
            Queue = r.GetInt64(0), Key = r.GetString(1), Post = JsonSerializer.Deserialize<Post>(r.GetString(2), Json) ?? new Post(), State = (ItemState)r.GetInt32(3),
            Note = r.IsDBNull(4) ? "" : r.GetString(4), Path = r.IsDBNull(5) ? "" : r.GetString(5), Added = FromTicks(r.GetInt64(6)) ?? DateTime.UtcNow,
            Seq = (int)r.GetInt64(7), SeqWidth = Math.Max(3, most.ToString().Length),
        }, ("$q", queue), ("$l", limit));
    }

    /// <summary>A queue by its name (any case), or a new one with that name.</summary>
    public long QueueNamed(string name)
    {
        var have = Rows("SELECT id FROM queues WHERE lower(name)=lower($n)", r => r.GetInt64(0), ("$n", name.Trim())).FirstOrDefault();
        return have > 0 ? have : AddQueue(name.Trim(), "");
    }

    public QueueInfo? Queue(long id) => Rows("SELECT id, name, folder, pinned, created FROM queues WHERE id=$i", r => new QueueInfo
    {
        Id = r.GetInt64(0), Name = r.GetString(1), Folder = r.IsDBNull(2) ? "" : r.GetString(2), Pinned = r.GetInt64(3) == 1, Created = FromTicks(r.GetInt64(4)) ?? DateTime.UtcNow,
    }, ("$i", id)).FirstOrDefault();

    // ---- history ----

    /// <summary>Adds a line to the history. Viewing, searching or opening the same thing again moves it to the top instead of repeating it.</summary>
    public void AddHistory(HistoryEntry h)
    {
        string post = h.Post is null ? "" : JsonSerializer.Serialize(h.Post, Json);
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            if (h.Kind is HistoryKind.Search or HistoryKind.SavedTag or HistoryKind.Viewed && h.Key.Length > 0)
            {
                using var del = c.CreateCommand(); del.Transaction = tx;
                del.CommandText = "DELETE FROM history WHERE kind=$k AND key=$key";
                del.Parameters.AddWithValue("$k", (int)h.Kind); del.Parameters.AddWithValue("$key", h.Key);
                del.ExecuteNonQuery();
            }
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO history(at, kind, title, detail, key, post, data) VALUES($a, $k, $t, $d, $key, $p, $x); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$a", h.At.ToUniversalTime().Ticks); cmd.Parameters.AddWithValue("$k", (int)h.Kind);
            cmd.Parameters.AddWithValue("$t", h.Title); cmd.Parameters.AddWithValue("$d", h.Detail); cmd.Parameters.AddWithValue("$key", h.Key);
            cmd.Parameters.AddWithValue("$p", post); cmd.Parameters.AddWithValue("$x", h.Data);
            h.Id = (long)cmd.ExecuteScalar()!;
            tx.Commit();
        }
    }

    /// <summary>The history, newest first: only the kinds asked for, and (when given) only lines containing the words.</summary>
    public List<HistoryEntry> History(IReadOnlyCollection<HistoryKind>? kinds, string find, int limit)
    {
        string where = "1=1";
        if (kinds is { Count: > 0 }) where += $" AND kind IN ({string.Join(",", kinds.Select(k => (int)k))})";
        if (find.Trim().Length > 0) where += " AND (title LIKE $f OR detail LIKE $f OR data LIKE $f)";
        return Rows($"SELECT id, at, kind, title, detail, key, post, data FROM history WHERE {where} ORDER BY at DESC LIMIT $l", r => new HistoryEntry
        {
            Id = r.GetInt64(0), At = FromTicks(r.GetInt64(1)) ?? DateTime.UtcNow, Kind = (HistoryKind)r.GetInt32(2), Title = r.GetString(3), Detail = r.GetString(4), Key = r.GetString(5),
            Post = r.IsDBNull(6) || r.GetString(6).Length == 0 ? null : JsonSerializer.Deserialize<Post>(r.GetString(6), Json), Data = r.IsDBNull(7) ? "" : r.GetString(7),
        }, ("$f", "%" + find.Trim() + "%"), ("$l", limit));
    }

    public Dictionary<HistoryKind, int> HistoryCounts() => Rows("SELECT kind, COUNT(*) FROM history GROUP BY kind", r => ((HistoryKind)r.GetInt32(0), r.GetInt32(1))).ToDictionary(x => x.Item1, x => x.Item2);

    public void DeleteHistory(long id) => Exec("DELETE FROM history WHERE id=$i", ("$i", id));

    public void ClearHistory(IReadOnlyCollection<HistoryKind>? kinds)
    {
        if (kinds is { Count: > 0 }) Exec($"DELETE FROM history WHERE kind IN ({string.Join(",", kinds.Select(k => (int)k))})");
        else Exec("DELETE FROM history");
    }
}
