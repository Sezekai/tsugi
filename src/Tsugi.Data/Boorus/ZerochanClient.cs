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
    public const int Limit = 250;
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
        try { text = await GetText($"{Base}/{PathOf(query)}?json&l={Limit}&p={page}&s=id", ct); }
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
}
