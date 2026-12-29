using System.IO;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// What Tsugi knows about each picture besides the sites' info: downloaded, favourited, in a queue, already on your PC, seen.
/// Held in memory (refreshed from the database when it changes) so the grid and the filters can ask quickly.
/// </summary>
public sealed class Marks : IMarks, IHaveFiles
{
    private readonly Db _db;
    private HashSet<string> _dlKeys = new(), _dlMd5 = new(), _favs = new(), _queued = new(), _seen = new();
    private Dictionary<string, string> _ownMd5 = new(), _ownPost = new();
    private readonly HashSet<string> _seenPending = new();
    private readonly object _lock = new();

    public Marks(Db db) { _db = db; Refresh(); _seen = db.SeenKeys(); }

    public void Refresh()
    {
        var (k, m) = _db.Downloaded();
        var (om, op) = _db.Owned();
        lock (_lock) { _dlKeys = k; _dlMd5 = m; _ownMd5 = om; _ownPost = op; _favs = _db.FavKeys(); _queued = _db.QueuedKeys(); }
    }

    public void RefreshQueued() { var q = _db.QueuedKeys(); lock (_lock) _queued = q; }

    public bool Downloaded(Entry e) { lock (_lock) return e.Copies.Any(c => _dlKeys.Contains(c.Key) || (c.Md5.Length == 32 && _dlMd5.Contains(c.Md5))); }
    public bool Favourited(Post p) { lock (_lock) return _favs.Contains(p.Key); }
    public void AddFav(Post p) { lock (_lock) _favs.Add(p.Key); }
    public void RemoveFav(Post p) { lock (_lock) _favs.Remove(p.Key); }
    public bool Favourited(Entry e) { lock (_lock) return e.Copies.Any(c => _favs.Contains(c.Key)); }
    public bool InQueue(Entry e) { lock (_lock) return e.Copies.Any(c => _queued.Contains(c.Key)); }
    public bool Owned(Entry e) { lock (_lock) return e.Copies.Any(c => (c.Md5.Length == 32 && _ownMd5.ContainsKey(c.Md5)) || _ownPost.ContainsKey(c.Key)); }
    public bool Seen(Entry e) { lock (_lock) return _seen.Contains(Blend.MatchKey(e.Best)) || e.Copies.Any(c => _seen.Contains(Blend.MatchKey(c))); }

    public TileMark Of(Entry e)
    {
        var m = TileMark.None;
        if (Owned(e)) m |= TileMark.Owned;
        if (Downloaded(e)) m |= TileMark.Downloaded;
        if (Favourited(e)) m |= TileMark.Favourited;
        if (InQueue(e)) m |= TileMark.Queued;
        if (!Seen(e)) m |= TileMark.New;
        return m;
    }

    /// <summary>Marks pictures as seen (scrolled past). Written to the database in batches.</summary>
    public void MarkSeen(IEnumerable<Entry> entries)
    {
        lock (_lock)
            foreach (var e in entries)
                foreach (var c in e.Copies)
                {
                    string k = Blend.MatchKey(c);
                    if (_seen.Add(k)) _seenPending.Add(k);
                }
    }

    public void MarkAllSeen(IEnumerable<Entry> entries) => MarkSeen(entries);

    public void Flush()
    {
        List<string> keys;
        lock (_lock) { if (_seenPending.Count == 0) return; keys = _seenPending.ToList(); _seenPending.Clear(); }
        _db.MarkSeen(keys);
    }

    public void ForgetSeen() { lock (_lock) { _seen.Clear(); _seenPending.Clear(); } _db.ForgetSeen(); }

    // ---- IHaveFiles (downloads skip what you have) ----

    public string? Owned(Post p)
    {
        lock (_lock)
        {
            if (p.Md5.Length == 32 && _ownMd5.TryGetValue(p.Md5, out var a) && File.Exists(a)) return a;
            if (_ownPost.TryGetValue(p.Key, out var b) && File.Exists(b)) return b;
        }
        return null;
    }

    public string? Downloaded(Post p)
    {
        // a file Tsugi saved before, still where it was put
        var path = _db.DownloadPath(p);
        return path is not null && File.Exists(path) ? path : null;
    }

    public void Remember(Post p, string path)
    {
        lock (_lock) { _dlKeys.Add(p.Key); if (p.Md5.Length == 32) _dlMd5.Add(p.Md5); }
    }
}
