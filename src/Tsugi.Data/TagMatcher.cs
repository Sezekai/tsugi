using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>The tag found for one site, how many posts it has there, and how it was found.</summary>
public sealed record SiteMatch(Site Site, string Query, int? Count, string How);

/// <summary>
/// Finds the same tag on each site: the same spelling first (snake_case, or Zerochan's Title Case), then the site's own
/// suggestions, then (for artists) Danbooru's list of the artist's other names. A match with 0 posts is still returned, so the
/// site strip can show it in amber for you to fix.
/// </summary>
public sealed class TagMatcher
{
    private readonly SiteClients _sites;
    public TagMatcher(SiteClients sites) { _sites = sites; }

    public async Task<SiteMatch> MatchAsync(string tag, Site from, Site to, CancellationToken ct)
    {
        string canon = TagText.Canonical(tag);
        var client = _sites[to];
        if (from == to) return new SiteMatch(to, tag, await SafeCount(client, tag, ct).ConfigureAwait(false), "as typed");

        string same = TagText.ForSite(tag, to);
        int? n = await SafeCount(client, same, ct).ConfigureAwait(false);
        if (n is > 0 || (n is null && to != Site.Zerochan)) return new SiteMatch(to, same, n, "same tag");

        // the site's own suggestions: an exact match in another spelling, or the closest name
        var names = new List<string> { tag };
        // artists: Danbooru knows their other names (Twitter handles, Pixiv names…)
        try
        {
            if (await _sites[Site.Danbooru].ArtistAsync(canon, ct) is { } art)
                names.AddRange(art.OtherNames.Where(o => o.Length >= 2 && !o.StartsWith("http")).Take(8));
        }
        catch { }
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // ask for suggestions with the whole name, without its qualifier, and with just its first word or two: a site that
            // spells "86_-eightysix-" as "86 Eighty-Six" only suggests it for "86"
            var hits = new List<TagHit>();
            foreach (var q in Prompts(name))
            {
                try { hits.AddRange(await client.SuggestAsync(q, ct).ConfigureAwait(false)); } catch (OperationCanceledException) { throw; } catch { }
                var found = Best(hits, name);
                if (found is not null)
                    return new SiteMatch(to, found.Name, found.Count, name.Equals(tag, StringComparison.OrdinalIgnoreCase) ? "the site's spelling" : $"from the artist's other name \"{name}\"");
            }
        }
        return new SiteMatch(to, same, n ?? 0, "no match found: check this one");
    }

    /// <summary>What to type into a site's suggestions to find <paramref name="name"/>: the name, then shorter.</summary>
    private static IEnumerable<string> Prompts(string name)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string full = name.Replace('_', ' ').Trim(), bare = Bare(name);
        var words = bare.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var q in new[] { full, bare, words.Length > 1 ? words[0] + " " + words[1] : "", words.Length > 0 ? words[0] : "" })
            if (q.Length >= 2 && seen.Add(q)) yield return q;
    }

    /// <summary>The suggestion that's the same name in another spelling (same letters and digits, ignoring spaces, dashes and
    /// case), the most used one first; or, for artists, the same name without its qualifier.</summary>
    private static TagHit? Best(List<TagHit> hits, string name)
    {
        string k = Squash(name), kb = Squash(Bare(name));
        return hits.Where(h => h.Count > 0 && Squash(h.Name) == k).OrderByDescending(h => h.Count).FirstOrDefault()
            ?? hits.Where(h => h.Count > 0 && Squash(Bare(h.Name)) == kb && h.Kind == TagKind.Artist).OrderByDescending(h => h.Count).FirstOrDefault();
    }

    /// <summary>"86 Eighty-Six" and "86_-eightysix-" → "86eightysix".</summary>
    public static string Squash(string s) => new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>"shikina_(mochigushi_)" → "shikina": the name without its bracketed qualifier, for searching suggestions.</summary>
    public static string Bare(string tag)
    {
        string t = tag.Replace('_', ' ').Trim();
        int b = t.IndexOf('(');
        return (b > 0 ? t[..b] : t).Trim();
    }

    private static async Task<int?> SafeCount(SiteClient c, string q, CancellationToken ct)
    {
        try
        {
            int? n = await c.CountAsync(q, ct).ConfigureAwait(false);
            if (n is null && c.Site == Site.Zerochan)
            {
                var page = await c.SearchAsync(q, null, ct).ConfigureAwait(false);
                return page.Posts.Count;          // Zerochan can't count; a page tells us whether there are any
            }
            return n;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Matches every site for a search that was written for <paramref name="from"/>.</summary>
    public async Task<Dictionary<Site, SiteMatch>> MatchAllAsync(string query, Site from, CancellationToken ct)
    {
        var res = new Dictionary<Site, SiteMatch>();
        var words = TagText.SplitQuery(query, from);
        foreach (var site in Sites.All)
        {
            if (words.Count == 1) { res[site] = await MatchAsync(words[0], from, site, ct).ConfigureAwait(false); continue; }
            // several tags: each is matched, then joined in the site's own way
            var parts = new List<string>(); string how = "same tags"; int? count = null;
            foreach (var w in words)
            {
                if (w.StartsWith('-') || TagText.IsMeta(w)) { if (!Sites.TitleCaseTags(site)) parts.Add(w); continue; }
                var m = await MatchAsync(w, from, site, ct).ConfigureAwait(false);
                parts.Add(m.Query);
                if (m.How.StartsWith("no match")) how = m.How;
            }
            string q = TagText.JoinQuery(parts, site);
            try { count = await _sites[site].CountAsync(q, ct).ConfigureAwait(false); } catch { }
            res[site] = new SiteMatch(site, q, count, how);
        }
        return res;
    }
}
