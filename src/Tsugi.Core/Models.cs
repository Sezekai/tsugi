namespace Tsugi.Core;

/// <summary>The boorus Tsugi knows. More can be added: a new value here, its row in <see cref="Sites"/>, and a site module.</summary>
public enum Site { Danbooru = 0, Gelbooru = 1, Zerochan = 2, Yandere = 3 }

public enum Rating { General = 0, Sensitive = 1, Questionable = 2, Explicit = 3, Unknown = 9 }

public enum MediaKind { Image = 0, Gif = 1, Video = 2 }

public enum TagKind { General = 0, Artist = 1, Copyright = 3, Character = 4, Meta = 5 }

/// <summary>Fixed facts about each site: its name, short badge, colour and web address.</summary>
public static class Sites
{
    public static readonly Site[] All = { Site.Danbooru, Site.Gelbooru, Site.Zerochan, Site.Yandere };

    public static string Name(Site s) => s switch
    {
        Site.Danbooru => "Danbooru", Site.Gelbooru => "Gelbooru", Site.Zerochan => "Zerochan", Site.Yandere => "yande.re", _ => s.ToString(),
    };

    /// <summary>The two-letter badge drawn on tiles.</summary>
    public static string Badge(Site s) => s switch { Site.Danbooru => "DB", Site.Gelbooru => "GB", Site.Zerochan => "ZC", Site.Yandere => "YR", _ => "??" };

    /// <summary>Each site's badge colour (#rrggbb), distinct from the status colours.</summary>
    public static string Colour(Site s) => s switch
    {
        Site.Danbooru => "#5b9bf0", Site.Gelbooru => "#4fc3c8", Site.Zerochan => "#c38bf0", Site.Yandere => "#f08fb4", _ => "#9a9aa2",
    };

    public static string Home(Site s) => s switch
    {
        Site.Danbooru => "https://danbooru.donmai.us", Site.Gelbooru => "https://gelbooru.com", Site.Zerochan => "https://www.zerochan.net", Site.Yandere => "https://yande.re", _ => "",
    };

    public static string PostPage(Site s, long id) => s switch
    {
        Site.Danbooru => $"https://danbooru.donmai.us/posts/{id}",
        Site.Gelbooru => $"https://gelbooru.com/index.php?page=post&s=view&id={id}",
        Site.Zerochan => $"https://www.zerochan.net/{id}",
        Site.Yandere => $"https://yande.re/post/show/{id}",
        _ => "",
    };

    /// <summary>True when the site writes tags with spaces and capitals ("Hatsune Miku") instead of snake_case.</summary>
    public static bool TitleCaseTags(Site s) => s == Site.Zerochan;

    public static bool TryParse(string? text, out Site site)
    {
        site = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim().ToLowerInvariant().Replace(".", "").Replace(" ", "");
        foreach (var s in All)
            if (Name(s).ToLowerInvariant().Replace(".", "") == t || s.ToString().ToLowerInvariant() == t || Badge(s).ToLowerInvariant() == t) { site = s; return true; }
        return false;
    }

    public static string RatingName(Rating r) => r switch
    {
        Rating.General => "General", Rating.Sensitive => "Sensitive", Rating.Questionable => "Questionable", Rating.Explicit => "Explicit", _ => "Unrated",
    };

    /// <summary>Each site's rating word or letter turned into Tsugi's four ratings.</summary>
    public static Rating ParseRating(string? r) => (r ?? "").Trim().ToLowerInvariant() switch
    {
        "g" or "general" => Rating.General,
        "s" or "sensitive" => Rating.Sensitive,
        // Moebooru's "s" means safe, which is General: its sites pass "safe" through ParseMoebooruRating
        "safe" => Rating.General,
        "q" or "questionable" => Rating.Questionable,
        "e" or "explicit" => Rating.Explicit,
        _ => Rating.Unknown,
    };

    /// <summary>yande.re (Moebooru): s = safe (General), q, e.</summary>
    public static Rating ParseMoebooruRating(string? r) => (r ?? "").Trim().ToLowerInvariant() switch
    {
        "s" or "safe" => Rating.General, "q" or "questionable" => Rating.Questionable, "e" or "explicit" => Rating.Explicit, _ => Rating.Unknown,
    };
}

/// <summary>One post on one site, with everything Tsugi keeps about it in the index.</summary>
public sealed class Post
{
    public Site Site { get; set; }
    public long Id { get; set; }
    /// <summary>The file's MD5 as the site gives it (lower case), or "" when the site doesn't say.</summary>
    public string Md5 { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Bytes; 0 when unknown (Gelbooru and Zerochan's lists don't say).</summary>
    public long FileSize { get; set; }
    /// <summary>The original's extension without the dot ("jpg", "png", "mp4", "zip"…); "" when unknown yet.</summary>
    public string Ext { get; set; } = "";
    public string FileUrl { get; set; } = "";
    public string SampleUrl { get; set; } = "";
    public string PreviewUrl { get; set; } = "";
    /// <summary>When it was posted (UTC). For Zerochan this is worked out from the post's number (<see cref="DateIsEstimate"/>).</summary>
    public DateTime CreatedUtc { get; set; }
    public bool DateIsEstimate { get; set; }
    public int? Score { get; set; }
    public int? FavCount { get; set; }
    public Rating Rating { get; set; } = Rating.Unknown;
    /// <summary>All tags, as the site writes them.</summary>
    public string[] Tags { get; set; } = Array.Empty<string>();
    public string[] Artists { get; set; } = Array.Empty<string>();
    public string[] Copyrights { get; set; } = Array.Empty<string>();
    public string[] Characters { get; set; } = Array.Empty<string>();
    public string[] Meta { get; set; } = Array.Empty<string>();
    public string Source { get; set; } = "";
    public long? ParentId { get; set; }
    public bool HasChildren { get; set; }
    public bool IsDeleted { get; set; }
    public bool HasNotes { get; set; }
    public bool HasComments { get; set; }
    public string Uploader { get; set; } = "";
    /// <summary>Seconds, for videos and animations; 0 otherwise or when unknown.</summary>
    public double Duration { get; set; }
    /// <summary>The site's main tag for the post (Zerochan names its files after it).</summary>
    public string PrimaryTag { get; set; } = "";
    /// <summary>For Danbooru ugoira: the converted video's address (downloaded instead of the zip of frames).</summary>
    public string VideoUrl { get; set; } = "";

    public string Key => PostKey.Of(Site, Id);
    public string PageUrl => Sites.PostPage(Site, Id);

    public MediaKind Kind => KindOf(DownloadExt);

    /// <summary>The extension of the file Tsugi downloads: Danbooru ugoira come as their converted video.</summary>
    public string DownloadExt => Ext == "zip" && VideoUrl.Length > 0 ? ExtOf(VideoUrl, "webm") : Ext;
    public string DownloadUrl => Ext == "zip" && VideoUrl.Length > 0 ? VideoUrl : FileUrl;

    public static MediaKind KindOf(string ext) => ext.ToLowerInvariant() switch
    {
        "gif" => MediaKind.Gif,
        "mp4" or "webm" or "mkv" or "mov" or "m4v" or "zip" or "swf" => MediaKind.Video,
        _ => MediaKind.Image,
    };

    public static string ExtOf(string url, string fallback = "")
    {
        if (string.IsNullOrEmpty(url)) return fallback;
        string u = url.Split('?', '#')[0];
        int slash = u.LastIndexOf('/'); if (slash >= 0) u = u[(slash + 1)..];
        int dot = u.LastIndexOf('.');
        return dot >= 0 && dot < u.Length - 1 ? u[(dot + 1)..].ToLowerInvariant() : fallback;
    }

    public double Megapixels => Width * (double)Height / 1_000_000.0;
    public double Aspect => Height > 0 ? Width / (double)Height : 1;
    public bool HasSource => !string.IsNullOrWhiteSpace(Source);
    public bool IsAnimated => Kind != MediaKind.Image;
}

public static class PostKey
{
    public static string Of(Site s, long id) => $"{(int)s}:{id}";
    public static bool TryParse(string key, out Site s, out long id)
    {
        s = default; id = 0;
        int c = key.IndexOf(':');
        if (c <= 0 || !int.TryParse(key.AsSpan(0, c), out int si) || !Enum.IsDefined(typeof(Site), si) || !long.TryParse(key.AsSpan(c + 1), out id)) return false;
        s = (Site)si;
        return true;
    }
}

/// <summary>
/// One tile in a blended view: a picture that may be on several sites. <see cref="Copies"/> holds each site's post (the first is
/// the best copy: the largest original), and <see cref="FromSearches"/> the saved tags it came from.
/// </summary>
public sealed class Entry
{
    public List<Post> Copies { get; } = new();
    public HashSet<long> FromSearches { get; } = new();
    public Post Best => Copies[0];
    public IEnumerable<Site> SitesOn => Copies.Select(c => c.Site).Distinct();
    public string Key => Best.Key;

    /// <summary>Per-site rank (0..1, 1 = top of its site) for score and favourites, filled by <see cref="Blend"/>.</summary>
    public double? ScoreRank { get; set; }
    public double? FavRank { get; set; }

    public DateTime Created => Copies.Where(c => !c.DateIsEstimate).Select(c => c.CreatedUtc).DefaultIfEmpty(Best.CreatedUtc).Min();
    public long FileSize => Copies.Max(c => c.FileSize);
    public int? Score => Copies.Where(c => c.Score.HasValue).Select(c => c.Score!.Value).DefaultIfEmpty().Max() is int m && Copies.Any(c => c.Score.HasValue) ? m : null;
    public int? FavCount => Copies.Any(c => c.FavCount.HasValue) ? Copies.Where(c => c.FavCount.HasValue).Max(c => c.FavCount!.Value) : null;
    public Rating Rating => Copies.Select(c => c.Rating).Where(r => r != Rating.Unknown).DefaultIfEmpty(Rating.Unknown).Max();
    public bool IsDeleted => Copies.All(c => c.IsDeleted);

    public IEnumerable<string> AllTags => Copies.SelectMany(c => c.Tags);
}

public sealed record Comment(string Author, DateTime CreatedUtc, string Body, int? Score);
public sealed record Note(int X, int Y, int Width, int Height, string Body);
public sealed record PoolInfo(Site Site, long Id, string Name, long[] PostIds);
public sealed record TagHit(string Name, int Count, TagKind Kind, string? AliasOf = null);
public sealed record ArtistInfo(string Name, string[] OtherNames, string[] Urls, string? Group);
/// <summary>A saved search kept on a site account (Danbooru's saved searches, with their labels).</summary>
public sealed record RemoteSearch(Site Site, string Query, string[] Labels);
