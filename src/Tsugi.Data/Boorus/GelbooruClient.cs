using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Tsugi.Core;

namespace Tsugi.Data.Boorus;

/// <summary>
/// Gelbooru's API (it needs your API key and user ID). Pages go backwards by post number with an id:&lt; tag, because page
/// numbers stop after 20,000 posts. Tag types come from a separate lookup, cached.
/// </summary>
public sealed class GelbooruClient : SiteClient
{
    public const string Base = "https://gelbooru.com/index.php";
    public const int Limit = 100;
    private static readonly ConcurrentDictionary<string, TagKind> Kinds = new();
    public GelbooruClient(AccountStore a) : base(a) { }
    public override Site Site => Site.Gelbooru;

    private string Auth => Me.Key.Length > 0 && Me.UserId.Length > 0 ? $"&api_key={Net.Enc(Me.Key)}&user_id={Net.Enc(Me.UserId)}" : "";

    public override async Task<SearchPage> SearchAsync(string query, string? cursor, CancellationToken ct)
    {
        string q = query.Trim();
        if (cursor is { Length: > 0 }) q += " id:<" + cursor;
        using var doc = await GetJson($"{Base}?page=dapi&s=post&q=index&json=1&limit={Limit}&tags={Net.Enc(q)}{Auth}", ct).ConfigureAwait(false);
        var root = doc.RootElement;
        int? total = root.TryProp("@attributes", out var at) ? at.IntOrNull("count") : null;
        var posts = new List<Post>();
        if (root.TryProp("post", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.Items()) if (Parse(e) is { } p) posts.Add(p);
        long min = posts.Count > 0 ? posts.Min(p => p.Id) : 0;
        return new SearchPage(posts, posts.Count >= Limit ? min.ToString(CultureInfo.InvariantCulture) : null, cursor is null ? total : null);
    }

    public static Post? Parse(JsonElement e)
    {
        string file = e.Str("file_url");
        if (file.Length == 0) return null;
        var tags = Split(e.Str("tags"));
        var p = new Post
        {
            Site = Site.Gelbooru,
            Id = e.Long("id"),
            Md5 = e.Str("md5"),
            Width = e.Int("width"),
            Height = e.Int("height"),
            Ext = Post.ExtOf(file),
            FileUrl = file,
            SampleUrl = e.Str("sample_url") is { Length: > 0 } s ? s : file,
            PreviewUrl = e.Str("preview_url"),
            CreatedUtc = ParseDate(e.Str("created_at")),
            Score = e.IntOrNull("score"),
            Rating = Sites.ParseRating(e.Str("rating")),
            Tags = tags,
            Source = e.Str("source"),
            ParentId = e.Long("parent_id") is long pid and > 0 ? pid : null,
            HasChildren = e.Bool("has_children"),
            HasNotes = e.Bool("has_notes"),
            HasComments = e.Bool("has_comments"),
            IsDeleted = e.Str("status") == "deleted",
            Uploader = e.Str("owner").Replace('_', ' '),
        };
        ApplyKinds(p);
        return p;
    }

    /// <summary>"Sat Dec 21 10:02:17 -0600 2024".</summary>
    public static DateTime ParseDate(string s)
    {
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 6 && parts[4].Length == 5)
        {
            string fixedTz = parts[4][..3] + ":" + parts[4][3..];
            string t = $"{parts[1]} {parts[2]} {parts[5]} {parts[3]} {fixedTz}";
            if (DateTimeOffset.TryParseExact(t, "MMM d yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.UtcDateTime;
        }
        return Utc(s);
    }

    private static void ApplyKinds(Post p)
    {
        TagKind K(string t) => Kinds.TryGetValue(t, out var k) ? k : TagKind.General;
        p.Artists = p.Tags.Where(t => K(t) == TagKind.Artist).ToArray();
        p.Copyrights = p.Tags.Where(t => K(t) == TagKind.Copyright).ToArray();
        p.Characters = p.Tags.Where(t => K(t) == TagKind.Character).ToArray();
        p.Meta = p.Tags.Where(t => K(t) == TagKind.Meta).ToArray();
    }

    public static TagKind Kind(int type) => type switch { 1 => TagKind.Artist, 3 => TagKind.Copyright, 4 => TagKind.Character, 5 => TagKind.Meta, _ => TagKind.General };

    /// <summary>Looks up the types of a post's tags Tsugi hasn't seen yet, so its artists and characters can be shown.</summary>
    public override async Task<Post> DetailsAsync(Post p, CancellationToken ct)
    {
        var unknown = p.Tags.Where(t => !Kinds.ContainsKey(t)).ToList();
        for (int i = 0; i < unknown.Count; i += 80)
        {
            var chunk = unknown.Skip(i).Take(80).ToList();
            using var doc = await GetJson($"{Base}?page=dapi&s=tag&q=index&json=1&limit=100&names={Net.Enc(string.Join(' ', chunk))}{Auth}", ct).ConfigureAwait(false);
            if (doc.RootElement.TryProp("tag", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.Items()) Kinds[e.Str("name")] = Kind(e.Int("type"));
            foreach (var t in chunk) Kinds.TryAdd(t, TagKind.General);
        }
        ApplyKinds(p);
        return p;
    }

    /// <summary>Remembers tag types known from elsewhere (the database), so they needn't be looked up again.</summary>
    public static void Remember(IEnumerable<(string tag, TagKind kind)> known) { foreach (var (t, k) in known) Kinds[t] = k; }

    public override async Task<int?> CountAsync(string query, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}?page=dapi&s=post&q=index&json=1&limit=0&tags={Net.Enc(query)}{Auth}", ct).ConfigureAwait(false);
        return doc.RootElement.TryProp("@attributes", out var at) ? at.IntOrNull("count") : null;
    }

    public override async Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct)
    {
        string t = TagText.ToSnake(text);
        if (t.Length == 0) return new();
        using var doc = await GetJson($"{Base}?page=dapi&s=tag&q=index&json=1&limit=12&orderby=count&name_pattern={Net.Enc(t)}%25{Auth}", ct).ConfigureAwait(false);
        if (!doc.RootElement.TryProp("tag", out var arr) || arr.ValueKind != JsonValueKind.Array) return new();
        return arr.Items().Select(e => new TagHit(e.Str("name"), e.Int("count"), Kind(e.Int("type")))).ToList();
    }

    public override async Task<List<Comment>> CommentsAsync(long id, CancellationToken ct)
    {
        string xml = await GetText($"{Base}?page=dapi&s=comment&q=index&post_id={id}{Auth}", ct).ConfigureAwait(false);
        try
        {
            return XDocument.Parse(xml).Descendants("comment").Select(c => new Comment(
                ((string?)c.Attribute("creator") ?? "").Replace('_', ' '),
                Utc((string?)c.Attribute("created_at") ?? ""),
                (string?)c.Attribute("body") ?? "", null)).OrderBy(c => c.CreatedUtc).ToList();
        }
        catch { return new(); }
    }

    public override async Task<List<Note>> NotesAsync(long id, CancellationToken ct)
    {
        try
        {
            string xml = await GetText($"{Base}?page=dapi&s=note&q=index&post_id={id}{Auth}", ct).ConfigureAwait(false);
            return XDocument.Parse(xml).Descendants("note").Select(n => new Note(
                (int?)n.Attribute("x") ?? 0, (int?)n.Attribute("y") ?? 0, (int?)n.Attribute("width") ?? 0, (int?)n.Attribute("height") ?? 0,
                (string?)n.Attribute("body") ?? "")).ToList();
        }
        catch { return new(); }
    }

    public override async Task<string?> TestAsync(CancellationToken ct)
    {
        if (Auth.Length == 0) return "Not signed in: add your Gelbooru API key and user ID (gelbooru.com → My Account → Options → API Access Credentials).";
        try { await SearchAsync("rating:general", null, ct).ConfigureAwait(false); return null; }
        catch (SiteException e) { return e.Message; }
    }

    // ---- favourites: Gelbooru's API can't add them, so Tsugi signs in to the website once and keeps its cookie ----

    public override bool NeedsWebSignIn => true;
    public override bool CanFavourite => Me.Cookie.Contains("pass_hash=");
    /// <summary>Your favourites: Gelbooru searches them with fav:your user ID.</summary>
    public override string? FavouritesQuery => Me.UserId.Length > 0 ? "fav:" + Me.UserId : null;

    public override async Task<string?> SignInWebAsync(string user, string password, CancellationToken ct)
    {
        var (status, body, cookies) = await Net.WebAsync($"{Base}?page=account&s=login&code=00",
            new Dictionary<string, string> { ["user"] = user, ["pass"] = password, ["submit"] = "Log in" }, null, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Tsugi", ct).ConfigureAwait(false);
        string? id = cookies["user_id"]?.Value, hash = cookies["pass_hash"]?.Value;
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(hash))
            return status is 200 or 302 ? "Gelbooru didn't sign you in: check the user name and password." : $"Gelbooru answered {status}.";
        Me.Cookie = $"user_id={id}; pass_hash={hash}";
        if (Me.UserId.Length == 0) Me.UserId = id;
        if (Me.User.Length == 0) Me.User = user;
        return null;
    }

    public override async Task UnfavouriteAsync(long id, CancellationToken ct)
    {
        if (!CanFavourite) throw new SiteException(Site, "Sign in to Gelbooru's website in Settings → Accounts to change favourites there.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct).ConfigureAwait(false);
        var (status, _, _) = await Net.WebAsync($"https://gelbooru.com/index.php?page=favorites&s=delete&id={id}", null, Me.Cookie, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Tsugi", ct).ConfigureAwait(false);
        if (status is not (200 or 301 or 302)) throw new SiteException(Site, $"Gelbooru didn't remove the favourite ({status}).", rateLimited: status == 429);
    }

    public override async Task FavouriteAsync(long id, CancellationToken ct)
    {
        if (!CanFavourite) throw new SiteException(Site, "Sign in to Gelbooru's website in Settings → Accounts to favourite there.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct).ConfigureAwait(false);
        var (status, body, _) = await Net.WebAsync($"https://gelbooru.com/public/addfav.php?id={id}", null, Me.Cookie, "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Tsugi", ct).ConfigureAwait(false);
        // Gelbooru answers 1 (already a favourite), 2 (not signed in) or 3 (added)
        string b = body.Trim();
        if (status != 200) throw new SiteException(Site, $"Gelbooru didn't take the favourite ({status}).", rateLimited: status == 429);
        if (b == "2") throw new SiteException(Site, "Gelbooru says you're not signed in: sign in again in Settings → Accounts.", needsSignIn: true);
    }
}
