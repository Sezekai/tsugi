using System.Text.Json;
using System.Text.RegularExpressions;
using Tsugi.Core;

namespace Tsugi.Data.Boorus;

/// <summary>
/// Zerochan's JSON (it needs your user name in every request). Tags are names like "Hatsune Miku", joined with commas. Lists
/// don't include dates, file sizes or the original's address: dates are worked out from post numbers, and the rest is read
/// from the post itself when it's opened or downloaded. Thumbnails use the 600 px JPEG (the list's own are AVIF).
/// </summary>
public sealed class ZerochanClient : SiteClient
{
    public const string Base = "https://www.zerochan.net";
    public const int Limit = 200;          // Zerochan sends at most 200 a page, whatever is asked
    public ZerochanClient(AccountStore a) : base(a) { }
    public override Site Site => Site.Zerochan;
    protected override string Agent => Net.UserAgent(Me.User);

    private static string PathOf(string query)
    {
        var tags = query.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(TagText.ToTitle);
        return string.Join(",", tags.Select(t => Uri.EscapeDataString(t).Replace("%20", "+")));
    }

    public override async Task<SearchPage> SearchAsync(string query, string? cursor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Me.User)) throw new SiteException(Site, "Zerochan needs your user name: add it in Settings → Accounts.", needsSignIn: true);
        int page = int.TryParse(cursor, out int pg) ? pg : 1;
        string text;
        // "fav:name" is someone's favourites (Zerochan keeps them at /fav/name)
        string path = query.StartsWith("fav:", StringComparison.OrdinalIgnoreCase) ? "fav/" + Uri.EscapeDataString(query[4..].Trim()) : PathOf(query);
        try { text = await GetText($"{Base}/{path}?json&l={Limit}&p={page}" + (path.StartsWith("fav/") ? "" : "&s=id"), ct); }
        catch (SiteException e) when (e.Message.Contains("404")) { return new SearchPage(new(), null, 0); }
        JsonDocument doc;
        try { doc = Net.ParseLenient(text); }
        catch (JsonException) { return new SearchPage(new(), null, 0); }       // no such tag: Zerochan answers with a web page
        using var _ = doc;
        var posts = new List<Post>();
        if (doc.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var e in items.EnumerateArray()) posts.Add(Parse(e));
        return new SearchPage(posts, posts.Count >= Limit ? (page + 1).ToString() : null);
    }

    /// <summary>How many posts a tag has: Zerochan's JSON doesn't say, its page does ("Zerochan has 72,823 Yu-Gi-Oh! anime images").</summary>
    public override async Task<int?> CountAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Me.User) || query.Trim().Length == 0) return null;
        string html;
        try { html = await GetText($"{Base}/{PathOf(query)}", ct); }
        catch (SiteException e) when (e.Message.Contains("404")) { return 0; }
        var m = Regex.Match(html, @"Zerochan has ([\d,]+) ");
        if (!m.Success) m = Regex.Match(html, @"([\d,]+) [^<>]{0,80}? images");
        return m.Success && int.TryParse(m.Groups[1].Value.Replace(",", ""), out int n) ? n : null;
    }

    public static string Dots(string tag) => tag.Trim().Replace(' ', '.');

    public static Post Parse(JsonElement e)
    {
        long id = e.Long("id");
        string primary = e.Str("tag");
        var tags = e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : Array.Empty<string>();
        string sample = primary.Length > 0 ? $"https://s1.zerochan.net/{Uri.EscapeDataString(Dots(primary)).Replace("%2E", ".")}.600.{id}.jpg" : "";
        return new Post
        {
            Site = Site.Zerochan,
            Id = id,
            Md5 = e.Str("md5"),
            Width = e.Int("width"),
            Height = e.Int("height"),
            PreviewUrl = sample,
            SampleUrl = sample,
            CreatedUtc = ZerochanDates.Estimate(id),
            DateIsEstimate = true,
            Tags = tags,
            PrimaryTag = primary,
            Source = e.Str("source"),
        };
    }

    /// <summary>Reads the post itself: the original's address and size, its MD5, and its main tag.</summary>
    public override async Task<Post> DetailsAsync(Post p, CancellationToken ct)
    {
        if (p.FileUrl.Length > 0 && p.FileSize > 0) return p;
        string text = await GetText($"{Base}/{p.Id}?json", ct);
        using var doc = Net.ParseLenient(text);
        var e = doc.RootElement;
        p.FileUrl = e.Str("full");
        p.Ext = Post.ExtOf(p.FileUrl, p.Ext);
        p.FileSize = e.Long("size", p.FileSize);
        if (e.Str("hash") is { Length: 32 } h) p.Md5 = h;
        if (e.Str("large") is { Length: > 0 } large) p.SampleUrl = large;
        if (e.Str("primary") is { Length: > 0 } pri) p.PrimaryTag = pri;
        if (p.Width == 0) { p.Width = e.Int("width"); p.Height = e.Int("height"); }
        return p;
    }

    /// <summary>The post's real date, read from its web page (Zerochan's API has none). Used to improve date estimates.</summary>
    public async Task<DateTime?> RealDateAsync(long id, CancellationToken ct)
    {
        string html = await GetText($"{Base}/{id}", ct);
        var m = Regex.Match(html, "datePublished\"\\s*:\\s*\"([^\"]+)\"");
        return m.Success ? Utc(m.Groups[1].Value) : null;
    }

    public override async Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct)
    {
        if (text.Trim().Length < 2) return new();
        string body = await GetText($"{Base}/suggest?json&q={Net.Enc(TagText.ToTitle(text))}&limit=12", ct);
        using var doc = Net.ParseLenient(body);
        if (!doc.RootElement.TryGetProperty("suggestions", out var arr) || arr.ValueKind != JsonValueKind.Array) return new();
        return arr.EnumerateArray().Select(e => new TagHit(e.Str("value"), e.Int("total"), KindOf(e.Str("type")))).ToList();
    }

    public static TagKind KindOf(string type) => type.ToLowerInvariant() switch
    {
        "mangaka" or "artist" or "studio" => TagKind.Artist,
        "character" => TagKind.Character,
        "game" or "series" or "anime" or "manga" or "visual novel" or "light novel" or "franchise" or "movie" or "webtoon" or "cartoon" or "novel" or "copyright" => TagKind.Copyright,
        "meta" or "source" => TagKind.Meta,
        _ => TagKind.General,
    };

    public override async Task<string?> TestAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Me.User)) return "Not set up: add your Zerochan user name.";
        try { await SearchAsync("Xenogears", null, ct); return null; }
        catch (SiteException e) { return e.Message; }
    }

    // ---- favourites: signed in to the website once (its cookie is kept), then the site's own Favourite button ----

    public override bool NeedsWebSignIn => true;
    public override bool CanFavourite => Me.Cookie.Contains("z_hash=");
    public override string? FavouritesQuery => Me.User.Length > 0 ? "fav:" + Me.User : null;

    public override async Task<string?> SignInWebAsync(string user, string password, CancellationToken ct)
    {
        var (status, _, cookies) = await Net.WebAsync($"{Base}/login",
            new Dictionary<string, string> { ["ref"] = "/", ["name"] = user, ["password"] = password, ["login"] = "Login" }, null, Agent, ct);
        string? id = cookies["z_id"]?.Value, hash = cookies["z_hash"]?.Value;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(hash))
            return status is 200 or 302 ? "Zerochan didn't sign you in: check the user name and password." : $"Zerochan answered {status}.";
        Me.Cookie = $"z_id={id}; z_hash={hash}";
        if (Me.User.Length == 0) Me.User = user;
        return null;
    }

    public override async Task FavouriteAsync(long id, CancellationToken ct)
    {
        if (!CanFavourite) throw new SiteException(Site, "Sign in to Zerochan's website in Settings → Accounts to favourite there.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct);
        var (status, body, _) = await Net.WebAsync($"{Base}/fav", new Dictionary<string, string> { ["id"] = id.ToString(), ["ajax"] = "1" }, Me.Cookie, Agent, ct);
        if (status is 401 or 403 || body.Contains("name=\"password\"")) throw new SiteException(Site, "Zerochan says you're not signed in: sign in again in Settings → Accounts.", needsSignIn: true);
        if (status is < 200 or >= 400) throw new SiteException(Site, $"Zerochan didn't take the favourite ({status}).", rateLimited: status == 429);
    }
}
