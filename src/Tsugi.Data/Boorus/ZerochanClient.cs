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
        if (query.StartsWith("fav:", StringComparison.OrdinalIgnoreCase)) return await FavPageAsync(query[4..].Trim(), page, ct).ConfigureAwait(false);
        string path = PathOf(query);
        try { text = await GetText($"{Base}/{path}?json&l={Limit}&p={page}&s=id", ct).ConfigureAwait(false); }
        catch (SiteException e) when (e.Message.Contains("404")) { return new SearchPage(new(), null, 0); }
        JsonDocument doc;
        try { doc = Net.ParseLenient(text); }
        catch (JsonException) { return new SearchPage(new(), null, 0); }       // no such tag: Zerochan answers with a web page
        using var _ = doc;
        var posts = new List<Post>();
        if (doc.RootElement.TryProp("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var e in items.Items()) posts.Add(Parse(e));
        return new SearchPage(posts, posts.Count >= Limit ? (page + 1).ToString() : null);
    }

    /// <summary>Preview sizes read so far (the preview has the original's shape, so it stands in until the details are read).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<long, (int w, int h)> SizeCache = new();

    private static readonly Regex FavItem = new(@"""url""\s*:\s*""(https://static\.zerochan\.net/[^""]*?\.full\.(\d+)\.(\w+))""", RegexOptions.Compiled);
    private static readonly Regex FavName = new(@"""name""\s*:\s*""([^""]*)""\s*,\s*""url""\s*:\s*""https://static\.zerochan\.net/[^""]*?\.full\.(\d+)\.", RegexOptions.Compiled);

    /// <summary>
    /// Someone's favourites. Zerochan's JSON for /fav/name answers with an error, so the web page is read instead
    /// (24 a page, newest favourite first) and each post's details are read from its own JSON.
    /// </summary>
    private async Task<SearchPage> FavPageAsync(string user, int page, CancellationToken ct)
    {
        string html;
        try { html = await GetText($"{Base}/fav/{Uri.EscapeDataString(user)}?p={page}", ct).ConfigureAwait(false); }
        catch (SiteException e) when (e.Message.Contains("404")) { return new SearchPage(new(), null, 0); }
        var names = new Dictionary<long, string>();
        foreach (Match m in FavName.Matches(html)) names.TryAdd(long.Parse(m.Groups[2].Value), System.Net.WebUtility.HtmlDecode(Regex.Unescape(m.Groups[1].Value)));
        var found = new List<(long id, string full)>();
        foreach (Match m in FavItem.Matches(html))
        {
            long id = long.Parse(m.Groups[2].Value);
            if (found.All(f => f.id != id)) found.Add((id, Regex.Unescape(m.Groups[1].Value)));
        }
        // the page gives each post's main tag and file; the size comes from the first bytes of its preview
        // (the picture servers, quick and not rationed), and the rest of the details when the post is opened
        var posts = found.Select(f =>
        {
            string name = names.TryGetValue(f.id, out var n) ? n : "";
            string sample = f.full.Replace("static.zerochan.net", "s1.zerochan.net").Replace(".full.", ".600.");
            sample = sample[..(sample.LastIndexOf('.') + 1)] + "jpg";
            var p = new Post
            {
                Site = Site.Zerochan, Id = f.id, FileUrl = f.full, Ext = Post.ExtOf(f.full, "jpg"), PrimaryTag = name,
                Tags = name.Length > 0 ? new[] { name } : Array.Empty<string>(),
                PreviewUrl = sample, SampleUrl = sample,
                CreatedUtc = ZerochanDates.Estimate(f.id), DateIsEstimate = true,
            };
            if (SizeCache.TryGetValue(f.id, out var sz)) { p.Width = sz.w; p.Height = sz.h; }
            return p;
        }).ToList();
        using var gate = new SemaphoreSlim(8);
        await Task.WhenAll(posts.Where(p => p.Width == 0).Select(async p =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var (w, h) = await Net.ImageSizeAsync(p.SampleUrl, ct).ConfigureAwait(false);
                if (w > 0) { p.Width = w; p.Height = h; SizeCache[p.Id] = (w, h); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        var total = Regex.Match(html, @"data-total=""(\d+)""");
        int pages = total.Success ? int.Parse(total.Groups[1].Value) : page;
        return new SearchPage(posts, page < pages && posts.Count > 0 ? (page + 1).ToString() : null);
    }

    /// <summary>How many posts a tag has: Zerochan's JSON doesn't say, its page does ("Zerochan has 72,823 Yu-Gi-Oh! anime images").</summary>
    public override async Task<int?> CountAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Me.User) || query.Trim().Length == 0) return null;
        string html;
        if (query.StartsWith("fav:", StringComparison.OrdinalIgnoreCase))
        {
            // "page 1 of 31" at 24 a page: the last page is read for the exact number
            try { html = await GetText($"{Base}/fav/{Uri.EscapeDataString(query[4..].Trim())}", ct).ConfigureAwait(false); } catch (SiteException) { return null; }
            var t = Regex.Match(html, @"data-total=""(\d+)""");
            if (!t.Success) return FavItem.Matches(html).Select(m => m.Groups[2].Value).Distinct().Count();
            int pages = int.Parse(t.Groups[1].Value);
            try { var last = await GetText($"{Base}/fav/{Uri.EscapeDataString(query[4..].Trim())}?p={pages}", ct).ConfigureAwait(false); return (pages - 1) * 24 + FavItem.Matches(last).Select(m => m.Groups[2].Value).Distinct().Count(); }
            catch (SiteException) { return pages * 24; }
        }
        try { html = await GetText($"{Base}/{PathOf(query)}", ct).ConfigureAwait(false); }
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
        var tags = e.TryProp("tags", out var t) && t.ValueKind == JsonValueKind.Array ? t.Items().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : Array.Empty<string>();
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
        string text = await GetText($"{Base}/{p.Id}?json", ct).ConfigureAwait(false);
        using var doc = Net.ParseLenient(text);
        var e = doc.RootElement;
        p.FileUrl = e.Str("full");
        p.Ext = Post.ExtOf(p.FileUrl, p.Ext);
        p.FileSize = e.Long("size", p.FileSize);
        if (e.Str("hash") is { Length: 32 } h) p.Md5 = h;
        if (e.Str("large") is { Length: > 0 } large) p.SampleUrl = large;
        if (e.Str("primary") is { Length: > 0 } pri) p.PrimaryTag = pri;
        if (e.Int("width") > 0) { p.Width = e.Int("width"); p.Height = e.Int("height"); }
        if (p.Tags.Length <= 1 && e.TryProp("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
            p.Tags = tg.Items().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray();
        if (p.Source.Length == 0) p.Source = e.Str("source");
        return p;
    }

    /// <summary>The post's real date, read from its web page (Zerochan's API has none). Used to improve date estimates.</summary>
    public async Task<DateTime?> RealDateAsync(long id, CancellationToken ct)
    {
        string html = await GetText($"{Base}/{id}", ct).ConfigureAwait(false);
        var m = Regex.Match(html, "datePublished\"\\s*:\\s*\"([^\"]+)\"");
        return m.Success ? Utc(m.Groups[1].Value) : null;
    }

    public override async Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct)
    {
        if (text.Trim().Length < 2) return new();
        string body = await GetText($"{Base}/suggest?json&q={Net.Enc(TagText.ToTitle(text))}&limit=12", ct).ConfigureAwait(false);
        using var doc = Net.ParseLenient(body);
        if (!doc.RootElement.TryProp("suggestions", out var arr) || arr.ValueKind != JsonValueKind.Array) return new();
        return arr.Items().Select(e => new TagHit(e.Str("value"), e.Int("total"), KindOf(e.Str("type")))).ToList();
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
        try { await SearchAsync("Xenogears", null, ct).ConfigureAwait(false); return null; }
        catch (SiteException e) { return e.Message; }
    }

    // ---- favourites: signed in to the website once (its cookie is kept), then the site's own Favourite button ----

    public override bool NeedsWebSignIn => true;
    public override bool CanFavourite => Me.Cookie.Contains("z_hash=");
    public override string? FavouritesQuery => Me.User.Length > 0 ? "fav:" + Me.User : null;

    public override async Task<string?> SignInWebAsync(string user, string password, CancellationToken ct)
    {
        var (status, _, cookies) = await Net.WebAsync($"{Base}/login",
            new Dictionary<string, string> { ["ref"] = "/", ["name"] = user, ["password"] = password, ["login"] = "Login" }, null, Agent, ct).ConfigureAwait(false);
        string? id = cookies["z_id"]?.Value, hash = cookies["z_hash"]?.Value;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(hash))
            return status is 200 or 302 ? "Zerochan didn't sign you in: check the user name and password." : $"Zerochan answered {status}.";
        Me.Cookie = $"z_id={id}; z_hash={hash}";
        if (Me.User.Length == 0) Me.User = user;
        return null;
    }

    // Zerochan's Favourite button switches: it answers 1 when it added the favourite, anything else when it took it away
    private async Task<bool> ToggleFavAsync(long id, CancellationToken ct)
    {
        if (!CanFavourite) throw new SiteException(Site, "Sign in to Zerochan's website in Settings → Accounts to change favourites there.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct).ConfigureAwait(false);
        var (status, body, _) = await Net.WebAsync($"{Base}/fav", new Dictionary<string, string> { ["id"] = id.ToString(), ["ajax"] = "1", ["inline"] = "1" }, Me.Cookie, Agent, ct).ConfigureAwait(false);
        if (status is 401 or 403 || body.Contains("name=\"password\"") || body.Contains("/register")) throw new SiteException(Site, "Zerochan says you're not signed in: sign in again in Settings → Accounts.", needsSignIn: true);
        if (status is < 200 or >= 400) throw new SiteException(Site, $"Zerochan didn't change the favourite ({status}).", rateLimited: status == 429);
        return body.Trim() == "1";
    }

    public override async Task FavouriteAsync(long id, CancellationToken ct)
    {
        // already a favourite: the button took it away, so press it again
        if (!await ToggleFavAsync(id, ct).ConfigureAwait(false)) await ToggleFavAsync(id, ct).ConfigureAwait(false);
    }

    public override async Task UnfavouriteAsync(long id, CancellationToken ct)
    {
        if (await ToggleFavAsync(id, ct).ConfigureAwait(false)) await ToggleFavAsync(id, ct).ConfigureAwait(false);
    }
}
