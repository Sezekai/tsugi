using System.Text.Json;
using Tsugi.Core;

namespace Tsugi.Data.Boorus;

/// <summary>Danbooru's JSON API. Pages go backwards by post number (page=b123), which never runs out like page numbers do.</summary>
public sealed class DanbooruClient : SiteClient
{
    public const string Base = "https://danbooru.donmai.us";
    public const int Limit = 200;
    public DanbooruClient(AccountStore a) : base(a) { }
    public override Site Site => Site.Danbooru;

    private string Auth => Me.User.Length > 0 && Me.Key.Length > 0 ? $"&login={Net.Enc(Me.User)}&api_key={Net.Enc(Me.Key)}" : "";

    public override async Task<SearchPage> SearchAsync(string query, string? cursor, CancellationToken ct)
    {
        string url = $"{Base}/posts.json?limit={Limit}&tags={Net.Enc(query.Trim())}&page={Net.Enc(cursor ?? "1")}{Auth}";
        using var doc = await GetJson(url, ct).ConfigureAwait(false);
        var posts = new List<Post>();
        int hidden = 0; long min = long.MaxValue;
        foreach (var e in doc.RootElement.Items())
        {
            long id = e.Long("id");
            if (id > 0) min = Math.Min(min, id);
            var p = Parse(e);
            if (p is null) { hidden++; continue; }
            posts.Add(p);
        }
        int n = doc.RootElement.GetArrayLength();
        // ordfav: (your favourites, newest favourite first) only works with page numbers
        if (query.TrimStart().StartsWith("ordfav:", StringComparison.OrdinalIgnoreCase))
            return new SearchPage(posts, n >= Limit && int.TryParse(cursor ?? "1", out int pg) && pg < 1000 ? (pg + 1).ToString() : null, null, hidden);
        return new SearchPage(posts, n >= Limit && min != long.MaxValue ? "b" + min : null, null, hidden);
    }

    /// <summary>A post from Danbooru's JSON; null when it's hidden from this account (no file address or MD5).</summary>
    public static Post? Parse(JsonElement e)
    {
        string md5 = e.Str("md5"), file = e.Str("file_url");
        if (md5.Length == 0 || file.Length == 0) return null;
        var p = new Post
        {
            Site = Site.Danbooru,
            Id = e.Long("id"),
            Md5 = md5,
            Width = e.Int("image_width"),
            Height = e.Int("image_height"),
            FileSize = e.Long("file_size"),
            Ext = e.Str("file_ext"),
            FileUrl = file,
            SampleUrl = e.Str("large_file_url"),
            PreviewUrl = e.Str("preview_file_url"),
            CreatedUtc = Utc(e.Str("created_at")),
            Score = e.IntOrNull("score"),
            FavCount = e.IntOrNull("fav_count"),
            Rating = Sites.ParseRating(e.Str("rating")),
            Tags = Split(e.Str("tag_string")),
            Artists = Split(e.Str("tag_string_artist")),
            Copyrights = Split(e.Str("tag_string_copyright")),
            Characters = Split(e.Str("tag_string_character")),
            Meta = Split(e.Str("tag_string_meta")),
            Source = e.Str("source"),
            ParentId = e.LongOrNull("parent_id"),
            HasChildren = e.Bool("has_children"),
            IsDeleted = e.Bool("is_deleted") || e.Bool("is_banned"),
            HasNotes = e.Str("last_noted_at").Length > 0,
            HasComments = e.Str("last_commented_at").Length > 0,
            Uploader = e.Str("uploader_id"),
        };
        if (e.TryProp("media_asset", out var ma) && ma.ValueKind == JsonValueKind.Object)
        {
            p.Duration = ma.Dbl("duration");
            if (ma.TryProp("variants", out var vs) && vs.ValueKind == JsonValueKind.Array)
                foreach (var v in vs.Items())
                    if (v.Str("type") == "360x360") p.PreviewUrl = v.Str("url");
                    else if (v.Str("type") == "720x720" && p.PreviewUrl.Length == 0) p.PreviewUrl = v.Str("url");
        }
        // ugoira: the zip of frames has a converted video as its sample, and that's what Tsugi shows and downloads
        if (p.Ext == "zip" && p.SampleUrl.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)) p.VideoUrl = p.SampleUrl;
        return p;
    }

    public override async Task<int?> CountAsync(string query, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/counts/posts.json?tags={Net.Enc(query)}{Auth}", ct).ConfigureAwait(false);
        return doc.RootElement.TryProp("counts", out var c) ? c.IntOrNull("posts") : null;
    }

    public override async Task<List<TagHit>> SuggestAsync(string text, CancellationToken ct)
    {
        string t = TagText.ToSnake(text);
        if (t.Length == 0) return new();
        using var doc = await GetJson($"{Base}/tags.json?search%5Bname_or_alias_matches%5D={Net.Enc(t)}*&search%5Border%5D=count&search%5Bhide_empty%5D=true&limit=12&only=name,post_count,category{Auth}", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Select(e => new TagHit(e.Str("name"), e.Int("post_count"), Kind(e.Int("category")))).ToList();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> TagCounts = new();

    /// <summary>Danbooru names files after the characters and copyright with the most posts, so put them in that order.</summary>
    public override async Task<Post> ForSavingAsync(Post p, CancellationToken ct)
    {
        if (p.Characters.Length < 2 && p.Copyrights.Length < 2) return p;
        var need = p.Characters.Concat(p.Copyrights).Where(t => !TagCounts.ContainsKey(t)).Distinct().ToList();
        for (int i = 0; i < need.Count; i += 50)
        {
            string names = string.Join(",", need.Skip(i).Take(50));
            using var doc = await GetJson($"{Base}/tags.json?search%5Bname_comma%5D={Net.Enc(names)}&only=name,post_count&limit=100{Auth}", ct).ConfigureAwait(false);
            foreach (var e in doc.RootElement.Items()) TagCounts[e.Str("name")] = e.Long("post_count");
        }
        long Count(string t) => TagCounts.TryGetValue(t, out long n) ? n : 0;
        p.Characters = p.Characters.OrderByDescending(Count).ToArray();
        p.Copyrights = p.Copyrights.OrderByDescending(Count).ToArray();
        return p;
    }

    public static TagKind Kind(int category) => category switch { 1 => TagKind.Artist, 3 => TagKind.Copyright, 4 => TagKind.Character, 5 => TagKind.Meta, _ => TagKind.General };

    public override async Task<List<Comment>> CommentsAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/comments.json?search%5Bpost_id%5D={id}&group_by=comment&limit=200&only=id,body,created_at,score,is_deleted,creator%5Bname%5D{Auth}", ct).ConfigureAwait(false);
        var l = new List<Comment>();
        foreach (var e in doc.RootElement.Items())
        {
            if (e.Bool("is_deleted")) continue;
            string who = e.TryProp("creator", out var c) ? c.Str("name") : "";
            l.Add(new Comment(who.Replace('_', ' '), Utc(e.Str("created_at")), e.Str("body"), e.IntOrNull("score")));
        }
        return l.OrderBy(c => c.CreatedUtc).ToList();
    }

    public override async Task<List<Note>> NotesAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/notes.json?search%5Bpost_id%5D={id}&search%5Bis_active%5D=true&limit=200&only=x,y,width,height,body{Auth}", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Select(e => new Note(e.Int("x"), e.Int("y"), e.Int("width"), e.Int("height"), e.Str("body"))).ToList();
    }

    public override async Task<List<PoolInfo>> PoolsAsync(long id, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/pools.json?search%5Bpost_ids_include_all%5D={id}&only=id,name,post_ids{Auth}", ct).ConfigureAwait(false);
        return doc.RootElement.Items().Select(e => new PoolInfo(Site.Danbooru, e.Long("id"), e.Str("name").Replace('_', ' '),
            e.TryProp("post_ids", out var ids) ? ids.Items().Select(x => x.GetInt64()).ToArray() : Array.Empty<long>())).ToList();
    }

    public override async Task<ArtistInfo?> ArtistAsync(string tag, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/artists.json?search%5Bname%5D={Net.Enc(TagText.ToSnake(tag))}&only=name,other_names,group_name,is_deleted,urls%5Burl,is_active%5D{Auth}", ct).ConfigureAwait(false);
        foreach (var e in doc.RootElement.Items())
        {
            if (e.Bool("is_deleted")) continue;
            var names = e.TryProp("other_names", out var on) ? on.Items().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : Array.Empty<string>();
            var urls = e.TryProp("urls", out var us) ? us.Items().Where(u => u.Bool("is_active")).Select(u => u.Str("url")).ToArray() : Array.Empty<string>();
            return new ArtistInfo(e.Str("name"), names, urls, e.Str("group_name") is { Length: > 0 } g ? g : null);
        }
        return null;
    }

    /// <summary>Finds an artist tag by one of their other names (a Twitter handle, a Zerochan name).</summary>
    public async Task<string?> ArtistByAnyNameAsync(string name, CancellationToken ct)
    {
        using var doc = await GetJson($"{Base}/artists.json?search%5Bany_name_matches%5D={Net.Enc(name)}&search%5Bis_deleted%5D=false&search%5Border%5D=post_count&limit=1&only=name{Auth}", ct).ConfigureAwait(false);
        foreach (var e in doc.RootElement.Items()) return e.Str("name");
        return null;
    }

    public override async Task<List<RemoteSearch>> SavedSearchesAsync(CancellationToken ct)
    {
        if (Auth.Length == 0) throw new SiteException(Site, "Sign in to Danbooru (Settings → Accounts) to import your saved searches.", needsSignIn: true);
        var all = new List<RemoteSearch>();
        for (int page = 1; page <= 20; page++)
        {
            using var doc = await GetJson($"{Base}/saved_searches.json?limit=1000&page={page}{Auth}", ct).ConfigureAwait(false);
            int n = 0;
            foreach (var e in doc.RootElement.Items())
            {
                n++;
                var labels = e.TryProp("labels", out var l) ? l.Items().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray() : Array.Empty<string>();
                all.Add(new RemoteSearch(Site.Danbooru, e.Str("query"), labels));
            }
            if (n < 1000) break;
        }
        return all;
    }

    /// <summary>ordfav: so your favourites come newest favourite first (paged by number).</summary>
    public override string? FavouritesQuery => Me.User.Length > 0 ? "ordfav:" + Me.User : null;

    public override async Task<string?> TestAsync(CancellationToken ct)
    {
        if (Auth.Length == 0) return "Not signed in: add your Danbooru login name and API key (danbooru.donmai.us → My Account → API Key).";
        try
        {
            using var doc = await GetJson($"{Base}/profile.json?only=name,level_string{Auth}", ct).ConfigureAwait(false);
            string name = doc.RootElement.Str("name");
            return name.Length > 0 ? null : "Danbooru didn't recognise the login name and API key.";
        }
        catch (SiteException e) { return e.Message; }
    }

    /// <summary>Adds a favourite (used by favourites sync).</summary>
    public override bool CanFavourite => Auth.Length > 0;
    public override async Task UnfavouriteAsync(long id, CancellationToken ct)
    {
        if (Auth.Length == 0) throw new SiteException(Site, "Sign in to Danbooru to change favourites.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"{Base}/favorites/{id}.json?{Auth.TrimStart('&')}");
        req.Headers.UserAgent.ParseAdd(Agent);
        using var resp = await Net.Client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 404)       // 404: wasn't a favourite
            throw new SiteException(Site, $"Danbooru didn't remove the favourite ({(int)resp.StatusCode}).", rateLimited: (int)resp.StatusCode == 429);
    }
    public override async Task FavouriteAsync(long id, CancellationToken ct)
    {
        if (Auth.Length == 0) throw new SiteException(Site, "Sign in to Danbooru to favourite.", needsSignIn: true);
        await Net.Gates[Site].WaitAsync(ct).ConfigureAwait(false);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/favorites.json?post_id={id}{Auth}");
        req.Headers.UserAgent.ParseAdd(Agent);
        using var resp = await Net.Client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode && (int)resp.StatusCode != 422)       // 422: already a favourite
            throw new SiteException(Site, $"Danbooru didn't take the favourite ({(int)resp.StatusCode}).", rateLimited: (int)resp.StatusCode == 429);
    }
}
