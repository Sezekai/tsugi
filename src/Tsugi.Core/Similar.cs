namespace Tsugi.Core;

/// <summary>Why two searches look like the same thing.</summary>
public enum SimilarWhy { SameTags = 0, SameTagsExtras = 1, Contains = 2, SameArtist = 3 }

/// <summary>A group of searches that look alike, with the reasons found between them.</summary>
public sealed class SimilarGroup<T>
{
    public List<T> Members { get; } = new();
    public List<(T a, T b, SimilarWhy why)> Links { get; } = new();
    public SimilarWhy Strongest => Links.Count == 0 ? SimilarWhy.SameTags : Links.Min(l => l.why);

    public static string Describe(SimilarWhy w) => w switch
    {
        SimilarWhy.SameTags => "Same tags",
        SimilarWhy.SameTagsExtras => "Same tags, different filters, sort or page",
        SimilarWhy.Contains => "One contains the other",
        SimilarWhy.SameArtist => "Same artist under another name",
        _ => "",
    };
}

/// <summary>
/// Finds searches that are the same or close: the same tags written differently (order, capitals, spaces or underscores,
/// Zerochan's Title Case), the same tags with extra filters/sort/page, one search containing another (2 tags vs 1 of them),
/// and the same artist under another name (given by <paramref name="sameName"/>, built from Danbooru's artist names and aliases).
/// </summary>
public static class Similar
{
    public static List<SimilarGroup<T>> Find<T>(IReadOnlyList<T> items, Func<T, HashSet<string>> tags, Func<T, string> extras, Func<string, string>? sameName = null)
    {
        int n = items.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
        void Join(int a, int b) { int ra = Root(a), rb = Root(b); if (ra != rb) parent[Math.Max(ra, rb)] = Math.Min(ra, rb); }

        var sets = items.Select(tags).ToList();
        var resolved = sets.Select(s => new HashSet<string>(s.Select(t => sameName?.Invoke(t) ?? t))).ToList();
        var ex = items.Select(extras).ToList();
        var links = new List<(int a, int b, SimilarWhy why)>();

        // exact sets: bucket by a key so big imports stay fast
        var buckets = new Dictionary<string, List<int>>();
        for (int i = 0; i < n; i++)
        {
            if (sets[i].Count == 0) continue;
            string k = string.Join(" ", sets[i].OrderBy(x => x, StringComparer.Ordinal));
            (buckets.TryGetValue(k, out var l) ? l : buckets[k] = new()).Add(i);
        }
        foreach (var b in buckets.Values)
            for (int x = 1; x < b.Count; x++)
            {
                links.Add((b[0], b[x], ex[b[0]] == ex[b[x]] ? SimilarWhy.SameTags : SimilarWhy.SameTagsExtras));
                Join(b[0], b[x]);
            }

        // the same after artist names are resolved
        var rbuckets = new Dictionary<string, List<int>>();
        if (sameName is not null)
        {
            for (int i = 0; i < n; i++)
            {
                if (resolved[i].Count == 0) continue;
                string k = string.Join(" ", resolved[i].OrderBy(x => x, StringComparer.Ordinal));
                (rbuckets.TryGetValue(k, out var l) ? l : rbuckets[k] = new()).Add(i);
            }
            foreach (var b in rbuckets.Values)
                for (int x = 1; x < b.Count; x++)
                    if (Root(b[0]) != Root(b[x])) { links.Add((b[0], b[x], SimilarWhy.SameArtist)); Join(b[0], b[x]); }
        }

        // containment: a smaller search's tags all inside a bigger one's. Indexed by tag so only searches sharing a tag are compared.
        var byTag = new Dictionary<string, List<int>>();
        for (int i = 0; i < n; i++) foreach (var t in resolved[i]) (byTag.TryGetValue(t, out var l) ? l : byTag[t] = new()).Add(i);
        for (int i = 0; i < n; i++)
        {
            if (resolved[i].Count == 0) continue;
            var rarest = resolved[i].OrderBy(t => byTag[t].Count).First();
            foreach (int j in byTag[rarest])
            {
                if (j == i || resolved[j].Count <= resolved[i].Count) continue;
                if (resolved[i].IsSubsetOf(resolved[j]) && Root(i) != Root(j)) { links.Add((i, j, SimilarWhy.Contains)); Join(i, j); }
            }
        }

        var groups = new Dictionary<int, SimilarGroup<T>>();
        for (int i = 0; i < n; i++)
        {
            int r = Root(i);
            if (!groups.TryGetValue(r, out var g)) groups[r] = g = new SimilarGroup<T>();
            g.Members.Add(items[i]);
        }
        foreach (var (a, b, why) in links) groups[Root(a)].Links.Add((items[a], items[b], why));
        return groups.Values.Where(g => g.Members.Count > 1).OrderBy(g => g.Strongest).ThenByDescending(g => g.Members.Count).ToList();
    }
}
