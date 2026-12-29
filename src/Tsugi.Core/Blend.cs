namespace Tsugi.Core;

/// <summary>The result of blending: the tiles in order, and what was left out of the sort because it had no value for it.</summary>
public sealed class BlendResult
{
    public List<Entry> Entries { get; init; } = new();
    /// <summary>How many tiles each site had with no value for the first sort (Zerochan has no scores…), left out of the view.</summary>
    public Dictionary<Site, int> LeftOut { get; init; } = new();
    public int Hidden { get; init; }            // removed by filters
    public int Total { get; init; }             // before filters

    /// <summary>"12 Zerochan posts have no score, so they're left out of this sort." or null.</summary>
    public string? LeftOutNote(SortKey key)
    {
        if (LeftOut.Count == 0) return null;
        int n = LeftOut.Values.Sum();
        string what = key switch
        {
            SortKey.Score => "no score", SortKey.Favourites => "no favourite count", SortKey.FileSize => "no file size yet",
            SortKey.Width or SortKey.Height or SortKey.Megapixels or SortKey.Aspect => "no size", _ => "no value for this sort",
        };
        string sites = string.Join(", ", LeftOut.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value:N0} from {Sites.Name(kv.Key)}"));
        return $"{n:N0} {(n == 1 ? "post has" : "posts have")} {what}, so {(n == 1 ? "it's" : "they're")} left out of this sort ({sites}).";
    }
}

/// <summary>
/// Joins posts from every site into one list of tiles: the same picture on several sites becomes one tile (matched by MD5), each
/// tile is checked against the filters, and the rest are sorted. Score and favourite sorts rank each post against the other posts
/// from its own site, so one site's bigger numbers don't push the others down.
/// </summary>
public static class Blend
{
    /// <summary>The order sites win ties in when choosing a tile's best copy (Danbooru's info is the richest).</summary>
    private static int SitePreference(Site s) => s switch { Site.Danbooru => 0, Site.Yandere => 1, Site.Gelbooru => 2, Site.Zerochan => 3, _ => 9 };

    /// <summary>Joins copies of the same picture. <paramref name="sources"/> gives, per post key, the saved tags it came from.</summary>
    public static List<Entry> Merge(IEnumerable<Post> posts, IReadOnlyDictionary<string, List<long>>? sources = null)
    {
        var byKey = new Dictionary<string, Entry>();
        var seen = new HashSet<string>();
        var list = new List<Entry>();
        foreach (var p in posts)
        {
            if (!seen.Add(p.Key)) { AddSources(byKey.GetValueOrDefault(MatchKey(p)), p, sources); continue; }
            string k = MatchKey(p);
            if (!byKey.TryGetValue(k, out var e))
            {
                e = new Entry();
                byKey[k] = e;
                list.Add(e);
            }
            e.Copies.Add(p);
            AddSources(e, p, sources);
        }
        foreach (var e in list)
            if (e.Copies.Count > 1)
                e.Copies.Sort((a, b) =>
                {
                    int c = b.FileSize.CompareTo(a.FileSize);
                    if (c != 0) return c;
                    c = ((long)b.Width * b.Height).CompareTo((long)a.Width * a.Height);
                    return c != 0 ? c : SitePreference(a.Site).CompareTo(SitePreference(b.Site));
                });
        return list;
    }

    private static void AddSources(Entry? e, Post p, IReadOnlyDictionary<string, List<long>>? sources)
    {
        if (e is null || sources is null || !sources.TryGetValue(p.Key, out var ids)) return;
        foreach (long id in ids) e.FromSearches.Add(id);
    }

    /// <summary>What makes two posts the same picture: the MD5, or failing that the exact size in pixels and bytes.</summary>
    public static string MatchKey(Post p)
    {
        if (p.Md5.Length == 32) return "m:" + p.Md5.ToLowerInvariant();
        if (p.FileSize > 0 && p.Width > 0) return $"s:{p.Width}x{p.Height}:{p.FileSize}";
        return "k:" + p.Key;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<Entry>, object> Ranked = new();

    /// <summary>Fills each tile's per-site rank (0..1) for score and favourites (once per list: filtering and sorting again
    /// doesn't change a post's place among its site's posts).</summary>
    public static void Rank(List<Entry> entries)
    {
        if (Ranked.TryGetValue(entries, out var n) && (int)n == entries.Count) return;
        Ranked.AddOrUpdate(entries, entries.Count);
        var all = entries.SelectMany(e => e.Copies).ToList();
        var scoreRank = Ranks(all, p => p.Score);
        var favRank = Ranks(all, p => p.FavCount);
        foreach (var e in entries)
        {
            double? s = null, f = null;
            foreach (var c in e.Copies)
            {
                if (scoreRank.TryGetValue(c, out double r) && (s is null || r > s)) s = r;
                if (favRank.TryGetValue(c, out double r2) && (f is null || r2 > f)) f = r2;
            }
            e.ScoreRank = s; e.FavRank = f;
        }
    }

    /// <summary>Each post's place among its own site's posts by a value: 1 for the highest, 0 for the lowest; equal values share a place.</summary>
    private static Dictionary<Post, double> Ranks(List<Post> posts, Func<Post, int?> value)
    {
        var res = new Dictionary<Post, double>(ReferenceEqualityComparer.Instance);
        foreach (var g in posts.Where(p => value(p).HasValue).GroupBy(p => p.Site))
        {
            var sorted = g.OrderBy(p => value(p)!.Value).ToList();
            int n = sorted.Count;
            int i = 0;
            while (i < n)
            {
                int j = i; int v = value(sorted[i])!.Value;
                while (j + 1 < n && value(sorted[j + 1])!.Value == v) j++;
                double place = n == 1 ? 1 : ((i + j) / 2.0) / (n - 1);
                for (int k = i; k <= j; k++) res[sorted[k]] = place;
                i = j + 1;
            }
        }
        return res;
    }

    /// <summary>Filters and sorts. <paramref name="now"/> is passed in so "last month" is testable.</summary>
    public static BlendResult Apply(List<Entry> entries, FilterSet f, IReadOnlyList<SortLevel> sort, IMarks? marks = null, DateTime? now = null, int randomSeed = 1, Func<Entry, long>? indexedAt = null, Func<Entry, string>? searchName = null, Func<Entry, long?>? favOrder = null)
    {
        marks ??= NoMarks.Instance;
        var t = now ?? DateTime.UtcNow;
        Rank(entries);
        var kept = new List<Entry>(entries.Count);
        foreach (var e in entries) if (Passes(e, f, marks, t)) kept.Add(e);

        var leftOut = new Dictionary<Site, int>();
        if (sort.Count > 0 && sort[0].Key is not (SortKey.Posted or SortKey.Site or SortKey.SavedTag or SortKey.Random or SortKey.Indexed))
        {
            var first = sort[0].Key;
            var withValue = new List<Entry>(kept.Count);
            foreach (var e in kept)
            {
                if (Value(e, first, indexedAt) is null) { var s = e.Best.Site; leftOut[s] = leftOut.GetValueOrDefault(s) + 1; }
                else withValue.Add(e);
            }
            kept = withValue;
        }

        var rnd = new Random(randomSeed);
        // no sort at all: the order given (a pool's own order). Otherwise each tile's values are worked out once, then sorted.
        if (sort.Count > 0 && kept.Count > 1)
        {
            int n = kept.Count;
            var vals = new double?[sort.Count][];
            var names = new string?[sort.Count][];
            for (int l = 0; l < sort.Count; l++)
            {
                var key = sort[l].Key;
                if (key == SortKey.Random) { var r = new double?[n]; for (int i = 0; i < n; i++) r[i] = rnd.Next(); vals[l] = r; }
                else if (key == SortKey.SavedTag && searchName is not null) { var nm = new string?[n]; for (int i = 0; i < n; i++) nm[i] = searchName(kept[i]); names[l] = nm; }
                else if (key == SortKey.Favourited) { var v = new double?[n]; for (int i = 0; i < n; i++) v[i] = favOrder?.Invoke(kept[i]) is long o ? -o : null; vals[l] = v; }
                else { var v = new double?[n]; for (int i = 0; i < n; i++) v[i] = Value(kept[i], key, indexedAt); vals[l] = v; }
            }
            var created = new long[n]; var site = new int[n]; var id = new long[n];
            for (int i = 0; i < n; i++) { var e = kept[i]; created[i] = e.Created.Ticks; site[i] = (int)e.Best.Site; id[i] = e.Best.Id; }
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, (a, b) =>
            {
                for (int l = 0; l < sort.Count; l++)
                {
                    int c;
                    if (names[l] is { } nm) c = string.Compare(nm[a], nm[b], StringComparison.OrdinalIgnoreCase);
                    else
                    {
                        double? va = vals[l][a], vb = vals[l][b];
                        if (va is null && vb is null) c = 0;
                        else if (va is null) return 1;      // missing values go last whichever way
                        else if (vb is null) return -1;
                        else c = va.Value.CompareTo(vb.Value);
                    }
                    if (sort[l].Descending) c = -c;
                    if (c != 0) return c;
                }
                // steady order: newest first, then by site and number
                int d = created[b].CompareTo(created[a]);
                if (d != 0) return d;
                d = site[a].CompareTo(site[b]);
                return d != 0 ? d : id[b].CompareTo(id[a]);
            });
            var sorted = new List<Entry>(n);
            foreach (int i in order) sorted.Add(kept[i]);
            kept = sorted;
        }
        return new BlendResult { Entries = kept, LeftOut = leftOut, Hidden = entries.Count - kept.Count - leftOut.Values.Sum(), Total = entries.Count };
    }

    /// <summary>The value a tile sorts by, or null when it has none.</summary>
    public static double? Value(Entry e, SortKey k, Func<Entry, long>? indexedAt = null) => k switch
    {
        SortKey.Posted => e.Created.Ticks,
        SortKey.Score => e.ScoreRank,
        SortKey.Favourites => e.FavRank,
        SortKey.FileSize => e.FileSize > 0 ? e.FileSize : null,
        SortKey.Width => e.Best.Width > 0 ? e.Best.Width : null,
        SortKey.Height => e.Best.Height > 0 ? e.Best.Height : null,
        SortKey.Megapixels => e.Best.Width > 0 ? e.Best.Megapixels : null,
        SortKey.Aspect => e.Best.Width > 0 && e.Best.Height > 0 ? e.Best.Aspect : null,
        SortKey.Site => (int)e.Best.Site,
        SortKey.Indexed => indexedAt?.Invoke(e) ?? 0,
        _ => 0,
    };

    public static bool Passes(Entry e, FilterSet f, IMarks marks, DateTime now)
    {
        var b = e.Best;
        if (!f.ShowDeleted && e.IsDeleted) return false;
        if (f.Ratings.Count > 0 && !f.Ratings.Contains(e.Rating)) return false;
        if (f.MinWidth is int mw && b.Width < mw) return false;
        if (f.MaxWidth is int xw && b.Width > xw) return false;
        if (f.MinHeight is int mh && b.Height < mh) return false;
        if (f.MaxHeight is int xh && b.Height > xh) return false;
        if (f.MinMegapixels is double mmp && b.Megapixels < mmp) return false;
        if (f.MaxMegapixels is double xmp && b.Megapixels > xmp) return false;
        long size = e.FileSize;
        if (f.MinBytes is long mb && (size <= 0 || size < mb)) return false;
        if (f.MaxBytes is long xb && (size <= 0 || size > xb)) return false;
        if (f.Orientation is { } o && b.Width > 0 && b.Height > 0)
        {
            double a = b.Aspect;
            bool ok = o switch { "portrait" => a < 0.95, "landscape" => a > 1.05, "square" => a >= 0.95 && a <= 1.05, _ => true };
            if (!ok) return false;
        }
        if (f.MinAspect is double ma && b.Aspect < ma) return false;
        if (f.MaxAspect is double xa && b.Aspect > xa) return false;
        if (f.Kinds.Count > 0 && !f.Kinds.Contains(b.Kind)) return false;
        if (f.Extensions.Count > 0 && !e.Copies.Any(c => f.Extensions.Contains(c.DownloadExt))) return false;
        var created = e.Created;
        if (f.PostedFrom is DateTime pf && created < pf.Date) return false;
        if (f.PostedTo is DateTime pt && created >= pt.Date.AddDays(1)) return false;
        if (f.WithinDays is int wd && created < now.AddDays(-wd)) return false;
        if (f.OlderThanDays is int od && created > now.AddDays(-od)) return false;
        if (f.MinScore.HasValue || f.MaxScore.HasValue)
        {
            if (e.Score is not int sc) return false;
            if (f.MinScore is int ms && sc < ms) return false;
            if (f.MaxScore is int xs && sc > xs) return false;
        }
        if (f.MinFavs.HasValue || f.MaxFavs.HasValue)
        {
            if (e.FavCount is not int fc) return false;
            if (f.MinFavs is int mf && fc < mf) return false;
            if (f.MaxFavs is int xf && fc > xf) return false;
        }
        if (f.OnlySites.Count > 0 && !e.SitesOn.Any(f.OnlySites.Contains)) return false;
        if (f.NotSites.Count > 0 && e.SitesOn.All(f.NotSites.Contains)) return false;
        if (f.OnSeveralSites == Tri.Yes && e.SitesOn.Count() < 2) return false;
        if (f.OnSeveralSites == Tri.No && e.SitesOn.Count() > 1) return false;
        if (f.MustHaveTags.Count > 0 || f.MustNotHaveTags.Count > 0)
        {
            var tags = new HashSet<string>(e.AllTags.Select(TagText.Canonical));
            foreach (var t in f.MustHaveTags) if (!tags.Contains(TagText.Canonical(t))) return false;
            foreach (var t in f.MustNotHaveTags) if (tags.Contains(TagText.Canonical(t))) return false;
        }
        if (!TriOk(f.Downloaded, () => marks.Downloaded(e))) return false;
        if (!TriOk(f.Favourited, () => marks.Favourited(e))) return false;
        if (!TriOk(f.InQueue, () => marks.InQueue(e))) return false;
        if (!TriOk(f.Owned, () => marks.Owned(e))) return false;
        if (!TriOk(f.Seen, () => marks.Seen(e))) return false;
        if (!TriOk(f.HasSource, () => e.Copies.Any(c => c.HasSource))) return false;
        if (!TriOk(f.HasParentOrChildren, () => e.Copies.Any(c => c.ParentId.HasValue || c.HasChildren))) return false;
        if (!string.IsNullOrWhiteSpace(f.Uploader) && !e.Copies.Any(c => string.Equals(c.Uploader, f.Uploader.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    private static bool TriOk(Tri t, Func<bool> v) => t == Tri.Any || (t == Tri.Yes) == v();
}
