using System.Text.RegularExpressions;

namespace Tsugi.Core;

/// <summary>
/// A saved tag: one name, the search used on each site (several on one site are searched as alternatives and blended), the sites
/// switched off, and the filters, sort and view it opens with.
/// </summary>
public sealed class SavedSearch
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public Dictionary<Site, List<string>> Queries { get; set; } = new();
    public HashSet<Site> Off { get; set; } = new();
    /// <summary>Words added to every site's search (for example -comic).</summary>
    public string Extra { get; set; } = "";
    public FilterSet Filters { get; set; } = new();
    public List<SortLevel> Sort { get; set; } = new() { new SortLevel(SortKey.Posted, true) };
    public string View { get; set; } = "";
    public HashSet<long> Categories { get; set; } = new();
    public bool Pinned { get; set; }
    /// <summary>Too big to keep in the index: works like a normal search.</summary>
    public bool LiveOnly { get; set; }
    /// <summary>Left out of the All saved tags view (still in its collections and the list).</summary>
    public bool HideFromAll { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>Where it was imported from, if it was ("Danbooru saved search", "Firefox bookmark: …").</summary>
    public string Origin { get; set; } = "";

    public IEnumerable<Site> ActiveSites => Sites.All.Where(s => !Off.Contains(s) && Queries.TryGetValue(s, out var q) && q.Count > 0);

    /// <summary>Every tag across every site, in canonical form (for finding similar searches).</summary>
    public HashSet<string> CanonicalTags() =>
        new(Queries.Values.SelectMany(qs => qs).SelectMany(q => Words(q)).Where(w => !TagText.IsMeta(w) && !w.StartsWith('-')).Select(TagText.Canonical));

    private static IEnumerable<string> Words(string q) => q.Contains(',') ? q.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : q.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The full search sent to a site: each alternative plus the extra words.</summary>
    public IEnumerable<string> SiteQueries(Site s)
    {
        if (Off.Contains(s) || !Queries.TryGetValue(s, out var qs)) yield break;
        foreach (var q in qs)
        {
            if (string.IsNullOrWhiteSpace(q)) continue;
            yield return string.IsNullOrWhiteSpace(Extra) ? q.Trim() : (Sites.TitleCaseTags(s) ? q.Trim() : q.Trim() + " " + Extra.Trim());
        }
    }

    public SavedSearch Clone() => System.Text.Json.JsonSerializer.Deserialize<SavedSearch>(System.Text.Json.JsonSerializer.Serialize(this))!;
}

public sealed class Category
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Colour { get; set; } = "#9b86ff";
    public int Order { get; set; }
}

/// <summary>A search found while importing: from a Danbooru saved search, a Firefox bookmark or a Boorusama backup.</summary>
public sealed class ImportedSearch
{
    public Site Site { get; set; }
    public List<string> Tags { get; set; } = new();
    public FilterSet Filters { get; set; } = new();
    public List<SortLevel> Sort { get; set; } = new();
    /// <summary>Metatags Tsugi has no filter for, kept as typed.</summary>
    public List<string> Unknown { get; set; } = new();
    public int? Page { get; set; }
    public string Source { get; set; } = "";        // "Danbooru saved search", "Firefox bookmark", "Boorusama backup"
    public string Title { get; set; } = "";         // the bookmark's title, the saved search's labels…
    public string Raw { get; set; } = "";           // the address or the search as written
    public List<string> Labels { get; set; } = new();

    public string Query => TagText.JoinQuery(Tags, Site);
    public HashSet<string> CanonicalTags() => new(Tags.Where(t => !t.StartsWith('-')).Select(TagText.Canonical));

    /// <summary>"rating, sort by score, page 3", for the review list.</summary>
    public string ExtrasText()
    {
        var bits = Filters.Describe().Select(d => d.label).ToList();
        if (Sort.Count > 0) bits.Add("sort: " + string.Join(", then ", Sort.Select(s => SearchText.SortName(s))));
        if (Page is int p && p > 1) bits.Add($"page {p} (dropped)");
        bits.AddRange(Unknown);
        return string.Join(" · ", bits);
    }
}

/// <summary>Reads searches: the words of a booru search (with metatags turned into filters and sorts), and links to booru searches.</summary>
public static class SearchText
{
    public static string SortName(SortLevel s) => (s.Key switch
    {
        SortKey.Posted => s.Descending ? "newest" : "oldest",
        SortKey.Score => "score", SortKey.Favourites => "favourites", SortKey.FileSize => "file size", SortKey.Width => "width",
        SortKey.Height => "height", SortKey.Megapixels => "megapixels", SortKey.Aspect => "shape", SortKey.Site => "site",
        SortKey.SavedTag => "saved tag", SortKey.Indexed => "recently added", SortKey.Random => "random", SortKey.Favourited => "last favourited", _ => s.Key.ToString(),
    }) + (s.Key is SortKey.Posted or SortKey.Random ? "" : s.Descending ? " ↓" : " ↑");

    /// <summary>Splits a search into tags and Tsugi filters/sorts. Metatags Tsugi can't use are returned in <c>Unknown</c>.</summary>
    public static ImportedSearch Parse(string query, Site site)
    {
        var res = new ImportedSearch { Site = site, Raw = query };
        foreach (var raw in TagText.SplitQuery(query, site))
        {
            string w = raw.Trim();
            if (w.Length == 0) continue;
            if (!TagText.IsMeta(w)) { res.Tags.Add(w); continue; }
            if (!ApplyMeta(w, res)) res.Unknown.Add(w);
        }
        return res;
    }

    private static readonly Regex Cmp = new(@"^(>=|<=|>|<|=)?(-?[\d.]+)(?:\.\.(-?[\d.]+))?([a-z]*)$", RegexOptions.Compiled);

    private static bool ApplyMeta(string word, ImportedSearch s)
    {
        bool neg = word.StartsWith('-');
        string w = word.TrimStart('-', '~');
        int c = w.IndexOf(':');
        string head = w[..c].ToLowerInvariant(), val = w[(c + 1)..].ToLowerInvariant();
        var f = s.Filters;
        switch (head)
        {
            case "rating":
            {
                var r = val switch { "g" or "general" => Rating.General, "s" or "sensitive" => s.Site == Site.Yandere ? Rating.General : Rating.Sensitive, "safe" => Rating.General, "q" or "questionable" => Rating.Questionable, "e" or "explicit" => Rating.Explicit, _ => Rating.Unknown };
                if (r == Rating.Unknown)
                {
                    // rating:g,s
                    var many = val.Split(',').Select(v => Sites.ParseRating(v)).Where(x => x != Rating.Unknown).ToList();
                    if (many.Count == 0) return false;
                    foreach (var m in many) f.Ratings.Add(m);
                    return true;
                }
                if (neg)
                {
                    if (f.Ratings.Count == 0) foreach (var x in new[] { Rating.General, Rating.Sensitive, Rating.Questionable, Rating.Explicit }) f.Ratings.Add(x);
                    f.Ratings.Remove(r);
                }
                else f.Ratings.Add(r);
                return true;
            }
            case "order":
            case "sort":
            {
                bool asc = val.EndsWith("_asc") || val.EndsWith(":asc");
                string k = Regex.Replace(val, "(_asc|_desc|:asc|:desc)$", "");
                SortKey? key = k switch
                {
                    "score" or "upvotes" => SortKey.Score, "favcount" or "fav" or "favorites" => SortKey.Favourites,
                    "id" or "date" or "created_at" or "updated" => SortKey.Posted, "filesize" => SortKey.FileSize,
                    "mpixels" or "resolution" => SortKey.Megapixels, "landscape" => SortKey.Aspect, "portrait" => SortKey.Aspect,
                    "random" => SortKey.Random, _ => null,
                };
                if (key is null) return false;
                bool desc = k switch
                {
                    "id" => val.EndsWith("desc"),          // order:id is oldest first on Danbooru
                    "portrait" => false,                   // narrowest first
                    _ => !asc,
                };
                s.Sort.Add(new SortLevel(key.Value, desc));
                return true;
            }
            case "score":
            case "favcount":
            case "width":
            case "height":
            case "mpixels":
            {
                var m = Cmp.Match(val);
                if (!m.Success) return false;
                double a = double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                double? b = m.Groups[3].Success ? double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
                string op = m.Groups[1].Value;
                double step = head == "mpixels" ? 0.0001 : 1;
                double? lo, hi;
                if (b.HasValue) { lo = a; hi = b; }
                else switch (op)
                {
                    case ">": lo = a + step; hi = null; break;
                    case ">=": lo = a; hi = null; break;
                    case "<": lo = null; hi = a - step; break;
                    case "<=": lo = null; hi = a; break;
                    default: lo = a; hi = a; break;
                }
                switch (head)
                {
                    case "score": f.MinScore = (int?)lo; f.MaxScore = (int?)hi; break;
                    case "favcount": f.MinFavs = (int?)lo; f.MaxFavs = (int?)hi; break;
                    case "width": f.MinWidth = (int?)lo; f.MaxWidth = (int?)hi; break;
                    case "height": f.MinHeight = (int?)lo; f.MaxHeight = (int?)hi; break;
                    case "mpixels": f.MinMegapixels = lo; f.MaxMegapixels = hi; break;
                }
                return true;
            }
            case "filesize":
            {
                var m = Cmp.Match(val);
                if (!m.Success) return false;
                long Mul(string u) => u switch { "kb" or "k" => 1024, "mb" or "m" => 1024 * 1024, "gb" => 1024L * 1024 * 1024, _ => 1 };
                long unit = Mul(m.Groups[4].Value);
                long a = (long)(double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * unit);
                string op = m.Groups[1].Value;
                if (op is ">" or ">=") f.MinBytes = a; else if (op is "<" or "<=") f.MaxBytes = a;
                else { f.MinBytes = (long)(a * 0.95); f.MaxBytes = (long)(a * 1.05); }
                return true;
            }
            case "filetype":
            case "type":
                foreach (var e in val.Split(',')) f.Extensions.Add(e.Trim('.'));
                return true;
            case "age":
            {
                // age:<1month, age:<2w, age:<1y
                var m = Regex.Match(val, @"^(<|>)?(\d+)(s|mi|h|d|w|mo|y|day|days|week|weeks|month|months|year|years)?$");
                if (!m.Success) return false;
                int n = int.Parse(m.Groups[2].Value);
                int days = m.Groups[3].Value switch { "w" or "week" or "weeks" => n * 7, "mo" or "month" or "months" => n * 30, "y" or "year" or "years" => n * 365, "h" or "s" or "mi" => 1, _ => n };
                if (m.Groups[1].Value == ">") f.OlderThanDays = days; else f.WithinDays = days;
                return true;
            }
            case "date":
            {
                var parts = val.Split("..");
                if (parts.Length == 2)
                {
                    if (DateTime.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d1)) f.PostedFrom = d1;
                    if (DateTime.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d2)) f.PostedTo = d2;
                    return true;
                }
                string v = val.TrimStart('>', '<', '=');
                if (!DateTime.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d)) return false;
                if (val.StartsWith('>')) f.PostedFrom = d; else if (val.StartsWith('<')) f.PostedTo = d; else { f.PostedFrom = d; f.PostedTo = d; }
                return true;
            }
            case "limit":
                return true;     // page size: meaningless in Tsugi
            case "status":
                if (val is "deleted" or "any" or "all") { f.ShowDeleted = !neg; return true; }
                return val is "active";
            default:
                return false;
        }
    }

    /// <summary>
    /// Reads a link to a booru search (a bookmark): the site, its tags, filters, sort and page. Null when the link isn't a search
    /// on a site Tsugi knows (it may be a post, a wiki page, or another booru).
    /// </summary>
    public static ImportedSearch? FromUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
        string host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        var q = ParseQueryString(u.Query);
        string path = u.AbsolutePath;
        ImportedSearch? Make(Site site, string tags, int? page)
        {
            var s = Parse(tags, site);
            s.Page = page; s.Raw = url;
            return s;
        }
        int? IntOf(string? v) => int.TryParse(v, out int n) ? n : null;

        if (host is "danbooru.donmai.us" or "safebooru.donmai.us" or "betabooru.donmai.us" or "testbooru.donmai.us")
        {
            if (!(path is "/" or "/posts" or "/posts/" or "/post" or "/post/index" or "/posts.json")) return null;
            string tags = q.GetValueOrDefault("tags") ?? q.GetValueOrDefault("q") ?? "";
            if (tags.Length == 0) return null;
            string? pg = q.GetValueOrDefault("page");
            return Make(Site.Danbooru, tags, pg is not null && !pg.StartsWith('a') && !pg.StartsWith('b') ? IntOf(pg) : null);
        }
        if (host is "gelbooru.com")
        {
            if (!path.EndsWith("index.php") || q.GetValueOrDefault("page") != "post" || q.GetValueOrDefault("s") != "list") return null;
            string tags = q.GetValueOrDefault("tags") ?? "";
            if (tags.Length == 0 || tags == "all") return null;
            int? pid = IntOf(q.GetValueOrDefault("pid"));
            return Make(Site.Gelbooru, tags, pid is int p ? p / 42 + 1 : null);
        }
        if (host is "yande.re")
        {
            if (!(path is "/post" or "/post/" or "/post/index" or "/post.json")) return null;
            string tags = q.GetValueOrDefault("tags") ?? "";
            if (tags.Length == 0) return null;
            return Make(Site.Yandere, tags, IntOf(q.GetValueOrDefault("page")));
        }
        if (host is "zerochan.net")
        {
            string p = Uri.UnescapeDataString(path.Trim('/').Replace('+', ' '));
            if (p == "search") p = (q.GetValueOrDefault("q") ?? "").Trim();
            if (p.Length == 0 || p.Contains('/') || p.All(char.IsDigit)) return null;
            string lower = p.ToLowerInvariant();
            if (lower is "login" or "register" or "forum" or "upload" or "tags" or "popular" or "random" or "user" or "about" or "faq" or "settings" or "fav" or "favorites" or "messages" or "notifications") return null;
            var s = Make(Site.Zerochan, p, IntOf(q.GetValueOrDefault("p")));
            string? sort = q.GetValueOrDefault("s");
            if (sort == "fav") s!.Sort.Add(new SortLevel(SortKey.Favourites, true));
            else if (sort == "random") s!.Sort.Add(new SortLevel(SortKey.Random, false));
            return s;
        }
        return null;
    }

    public static Dictionary<string, string> ParseQueryString(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int e = part.IndexOf('=');
            string k = e < 0 ? part : part[..e], v = e < 0 ? "" : part[(e + 1)..];
            try { k = Uri.UnescapeDataString(k.Replace('+', ' ')); v = Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { }
            d[k] = v;
        }
        return d;
    }

    /// <summary>True for a booru site Tsugi doesn't search yet (so importing can say why a bookmark was skipped).</summary>
    public static bool IsOtherBooru(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        string h = u.Host.ToLowerInvariant();
        return h.Contains("booru") || h.Contains("konachan") || h.Contains("e621") || h.Contains("sankaku") || h.Contains("rule34") || h.Contains("anime-pictures");
    }
}
