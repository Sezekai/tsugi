using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Tsugi.Core;

namespace Tsugi.Data.Boorus;

/// <summary>yande.re's Moebooru API (version 2, which includes tag types and pools). Browsed signed out unless you add an account.</summary>
public sealed class YandereClient : SiteClient
{
    public const string Base = "https://yande.re";
    public const int Limit = 100;
    public YandereClient(AccountStore a) : base(a) { }
    public override Site Site => Site.Yandere;

    public override async Task<SearchPage> SearchAsync(string query, string? cursor, CancellationToken ct)
    {
        string q = query.Trim();
        if (cursor is { Length: > 0 }) q += " id:<" + cursor;
        using var doc = await GetJson($"{Base}/post.json?api_version=2&include_tags=1&limit={Limit}&tags={Net.Enc(q)}", ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var kinds = new Dictionary<string, TagKind>();
        if (root.TryProp("tags", out var tg) && tg.ValueKind == JsonValueKind.Object)
            foreach (var kv in tg.EnumerateObject()) kinds[kv.Name] = KindOf(kv.Value.GetString() ?? "");
        var posts = new List<Post>();
        if (root.TryProp("posts", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.Items()) if (Parse(e, kinds) is { } p) posts.Add(p);
        int n = arr.ValueKind == JsonValueKind.Array ? arr.GetArrayLength() : 0;
        long min = posts.Count > 0 ? posts.Min(p => p.Id) : 0;
        return new SearchPage(posts, n >= Limit && min > 0 ? min.ToString(CultureInfo.InvariantCulture) : null);
    }

    public static TagKind KindOf(string t) => t switch { "artist" => TagKind.Artist, "copyright" => TagKind.Copyright, "character" => TagKind.Character, "circle" => TagKind.Artist, "faults" => TagKind.Meta, _ => TagKind.General };

    public static Post? Parse(JsonElement e, IReadOnlyDictionary<string, TagKind> kinds)
    {
        string file = e.Str("file_url");
        if (file.Length == 0) return null;
        var tags = Split(e.Str("tags"));
        TagKind K(string t) => kinds.TryGetValue(t, out var k) ? k : TagKind.General;
        return new Post
        {
            Site = Site.Yandere,
            Id = e.Long("id"),
            Md5 = e.Str("md5"),
            Width = e.Int("width"),
            Height = e.Int("height"),
            FileSize = e.Long("file_size"),
            Ext = e.Str("file_ext") is { Length: > 0 } x ? x : Post.ExtOf(file),
            FileUrl = file,
            SampleUrl = e.Str("sample_url"),
            PreviewUrl = e.Str("preview_url"),
            CreatedUtc = DateTimeOffset.FromUnixTimeSeconds(e.Long("created_at")).UtcDateTime,
            Score = e.IntOrNull("score"),
            Rating = Sites.ParseMoebooruRating(e.Str("rating")),
            Tags = tags,
            Artists = tags.Where(t => K(t) == TagKind.Artist).ToArray(),
            Copyrights = tags.Where(t => K(t) == TagKind.Copyright).ToArray(),
            Characters = tags.Where(t => K(t) == TagKind.Character).ToArray(),
            Meta = tags.Where(t => K(t) == TagKind.Meta).ToArray(),
            Source = e.Str("source"),
            ParentId = e.LongOrNull("parent_id"),
            HasChildren = e.Bool("has_children"),
            IsDeleted = e.Str("status") == "deleted",
            HasNotes = e.Long("last_noted_at") > 0,
            HasComments = e.Long("last_commented_at") > 0,
            Uploader = e.Str("author").Replace('_', ' '),
        };
    }

    public override async Task<int?> CountAsync(string query, CancellationToken ct)
    {
        string xml = await GetText($"{Base}/post.xml?limit=1&tags={Net.Enc(query)}", ct).ConfigureAwait(false);
        try { return (int?)XDocument.Parse(xml).Root?.Attribute("count"); } catch { return null; }
    }

    public override async Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct)
    {
        string t = TagText.ToSnake(text);
        if (t.Length == 0) return new();
        using var doc = await GetJson($"{Base}/tag.json?name={Net.Enc(t)}*&order=count&limit=12", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Select(e => new TagHit(e.Str("name"), e.Int("count"), e.Int("type") switch
        {
            1 => TagKind.Artist, 3 => TagKind.Copyright, 4 => TagKind.Character, 5 => TagKind.Artist, 6 => TagKind.Meta, _ => TagKind.General,
        })).ToList();
    }

    public override async Task<List<Comment>> CommentsAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/comment.json?post_id={id}", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Select(e => new Comment(e.Str("creator").Replace('_', ' '), Utc(e.Str("created_at")), e.Str("body"), null)).OrderBy(c => c.CreatedUtc).ToList();
    }

    public override async Task<List<Note>> NotesAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/note.json?post_id={id}", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Where(e => e.Str("is_active") != "false")
            .Select(e => new Note(e.Int("x"), e.Int("y"), e.Int("width"), e.Int("height"), e.Str("body"))).ToList();
    }

    public override async Task<List<PoolInfo>> PoolsAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/post.json?api_version=2&include_pools=1&limit=1&tags=id:{id}", ct).ConfigureAwait(false);
        var res = new List<PoolInfo>();
        if (!doc.RootElement.TryProp("pools", out var pools) || pools.ValueKind != JsonValueKind.Array) return res;
        foreach (var pl in pools.Items())
        {
            long pid = pl.Long("id");
            using var d2 = await GetJson($"{Base}/post.json?limit=200&tags=pool:{pid}", ct).ConfigureAwait(false);
            var ids = d2.RootElement.Items().Select(x => x.Long("id")).ToArray();
            res.Add(new PoolInfo(Site.Yandere, pid, pl.Str("name").Replace('_', ' '), ids));
        }
        return res;
    }

    public override async Task<string?> TestAsync(CancellationToken ct)
    {
        try { await SearchAsync("rating:s", null, ct).ConfigureAwait(false); return null; }
        catch (SiteException e) { return e.Message; }
    }
}
