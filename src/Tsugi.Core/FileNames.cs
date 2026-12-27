using System.Text;
using System.Text.RegularExpressions;

namespace Tsugi.Core;

/// <summary>
/// The name each site's own "Save As" gives a full-size file, so files saved from the website and from Tsugi are the same and
/// never fetched twice:
/// Danbooru  __agatsuma_zenitsu_kimetsu_no_yaiba_drawn_by_salmon88__88893e8e9bc0f36a273475f867ae57b6.jpg
/// Gelbooru  8fcf210ae8f1a88e988b10054ebacd52.jpg
/// Zerochan  Xenogears.full.4597509.jpg
/// yande.re  yande.re 324182 kirisame_marisa kyuri_tizu neko sweater touhou.jpg
/// Characters Windows doesn't allow in names become "_", as Firefox does when saving.
/// </summary>
public static class FileNames
{
    public static string WebName(Post p)
    {
        string ext = p.DownloadExt.Length > 0 ? p.DownloadExt : "jpg";
        string name = p.Site switch
        {
            Site.Danbooru => DanbooruName(p.Md5, p.Characters, p.Copyrights, p.Artists, ext),
            Site.Zerochan => ZerochanName(p, ext),
            _ => FromUrl(p.DownloadUrl) is { Length: > 0 } u ? u : (p.Md5.Length > 0 ? p.Md5 : p.Id.ToString()) + "." + ext,
        };
        return Safe(name);
    }

    /// <summary>Danbooru's download name: up to 5 characters, up to 5 copyrights, then "drawn by" the artists, made lower
    /// case with every run of other characters turned into one "_", between double underscores and the MD5.</summary>
    public static string DanbooruName(string md5, IReadOnlyList<string> characters, IReadOnlyList<string> copyrights, IReadOnlyList<string> artists, string ext)
    {
        var parts = new List<string>();
        if (characters.Count > 0) parts.Add(Sentence(Cap(characters)));
        if (copyrights.Count > 0) parts.Add(Sentence(Cap(copyrights)));
        if (artists.Count > 0) { parts.Add("drawn by"); parts.Add(Sentence(artists.ToList())); }
        string seo = string.Join(" ", parts).ToLowerInvariant();
        seo = Regex.Replace(seo, "[^a-z0-9]+", "_");
        seo = Regex.Replace(seo, "^_+|_+$", "");
        seo = Regex.Replace(seo, "_{2,}", "_");
        string stem = seo.Length > 0 ? $"__{seo}__{md5}" : md5;
        return $"{stem}.{ext}";
    }

    private static List<string> Cap(IReadOnlyList<string> tags)
    {
        var l = tags.Take(5).ToList();
        if (tags.Count > 5) l.Add($"and {tags.Count - 5} more");
        return l;
    }

    /// <summary>Ruby's to_sentence: "a", "a and b", "a, b, and c".</summary>
    private static string Sentence(List<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + ", and " + items[^1],
    };

    private static string ZerochanName(Post p, string ext)
    {
        if (FromUrl(p.FileUrl) is { Length: > 0 } u && u.Contains(".full.")) return u;
        string tag = (p.PrimaryTag.Length > 0 ? p.PrimaryTag : "Zerochan").Replace(' ', '.');
        return $"{tag}.full.{p.Id}.{ext}";
    }

    /// <summary>The file name at the end of an address, with %20 and the like turned back into characters.</summary>
    public static string FromUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        string u = url.Split('?', '#')[0];
        int slash = u.LastIndexOf('/');
        string last = slash >= 0 ? u[(slash + 1)..] : u;
        try { last = Uri.UnescapeDataString(last); } catch { }
        return last;
    }

    private static readonly char[] Bad = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    /// <summary>A name Windows accepts: forbidden characters become "_", no trailing dots or spaces, not too long.</summary>
    public static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name) sb.Append(c < 32 || Array.IndexOf(Bad, c) >= 0 ? '_' : c);
        string s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length == 0) s = "file";
        if (s.Length > 200)
        {
            string ext = Path.GetExtension(s);
            s = s[..(200 - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return s;
    }

    /// <summary>A free name in <paramref name="dir"/>: the name itself, else "name (2).ext", "name (3).ext"… Never overwrites.</summary>
    public static string Free(string dir, string name, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        string path = Path.Combine(dir, name);
        if (!exists(path)) return path;
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            path = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!exists(path)) return path;
        }
    }

    private static readonly Regex Md5InName = new("(?<![0-9a-f])([0-9a-f]{32})(?![0-9a-f])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>An MD5 written in a file's name (Danbooru and Gelbooru names carry one), or null.</summary>
    public static string? Md5FromName(string fileName)
    {
        var m = Md5InName.Match(Path.GetFileNameWithoutExtension(fileName));
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static readonly Regex ZerochanId = new(@"\.full\.(\d+)$", RegexOptions.Compiled);
    private static readonly Regex YandereId = new(@"^yande\.re (\d+)\b", RegexOptions.Compiled);

    /// <summary>The site and post number a saved file's name points to (Zerochan and yande.re names carry them), or null.</summary>
    public static (Site site, long id)? PostFromName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        var z = ZerochanId.Match(stem);
        if (z.Success && long.TryParse(z.Groups[1].Value, out long zid)) return (Site.Zerochan, zid);
        var y = YandereId.Match(stem);
        if (y.Success && long.TryParse(y.Groups[1].Value, out long yid)) return (Site.Yandere, yid);
        return null;
    }
}
