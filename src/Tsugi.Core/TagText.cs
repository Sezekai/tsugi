using System.Globalization;
using System.Text;

namespace Tsugi.Core;

/// <summary>Tag spelling: each site's own form, and a canonical form for comparing tags across sites.</summary>
public static class TagText
{
    /// <summary>Lower case, spaces and underscores the same, no extra spaces: "Hatsune Miku" and "hatsune_miku" compare equal.</summary>
    public static string Canonical(string tag)
    {
        var sb = new StringBuilder(tag.Length);
        bool sep = false;
        foreach (char ch in tag.Trim().ToLowerInvariant())
        {
            if (ch == '_' || char.IsWhiteSpace(ch)) { sep = sb.Length > 0; continue; }
            if (sep) { sb.Append('_'); sep = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>A tag written the way <paramref name="site"/> writes it: snake_case, or Zerochan's Title Case with spaces.</summary>
    public static string ForSite(string tag, Site site) => Sites.TitleCaseTags(site) ? ToTitle(tag) : ToSnake(tag);

    public static string ToSnake(string tag) => Canonical(tag);

    /// <summary>"hatsune_miku" → "Hatsune Miku"; "kimetsu_no_yaiba" → "Kimetsu no Yaiba"; brackets keep their words capitalised.</summary>
    public static string ToTitle(string tag)
    {
        string spaced = tag.Trim().Replace('_', ' ');
        if (spaced.Any(char.IsUpper)) return spaced;               // already written by hand
        var words = spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var small = new HashSet<string> { "no", "of", "the", "and", "to", "a", "an", "in", "on", "wa", "ga", "wo", "de", "ni" };
        for (int i = 0; i < words.Length; i++)
        {
            string w = words[i];
            string lead = "";
            while (w.Length > 0 && !char.IsLetterOrDigit(w[0])) { lead += w[0]; w = w[1..]; }
            if (w.Length == 0) { words[i] = lead; continue; }
            bool keepSmall = i > 0 && lead.Length == 0 && small.Contains(w);
            words[i] = lead + (keepSmall ? w : char.ToUpper(w[0], CultureInfo.InvariantCulture) + w[1..]);
        }
        return string.Join(' ', words);
    }

    /// <summary>The words of a search, keeping "quoted phrases" and Zerochan's spaced tags joined (they're split on commas there).</summary>
    public static List<string> SplitQuery(string query, Site site)
    {
        if (Sites.TitleCaseTags(site))
            return query.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    public static string JoinQuery(IEnumerable<string> tags, Site site) => Sites.TitleCaseTags(site) ? string.Join(",", tags) : string.Join(" ", tags);

    /// <summary>Metatags (rating:, order:, score:…) are filters, not tags.</summary>
    public static bool IsMeta(string word)
    {
        string w = word.TrimStart('-', '~').ToLowerInvariant();
        int c = w.IndexOf(':');
        if (c <= 0) return false;
        string head = w[..c];
        return head is "rating" or "order" or "sort" or "score" or "favcount" or "date" or "age" or "width" or "height" or "mpixels" or "ratio"
            or "filesize" or "filetype" or "status" or "limit" or "id" or "md5" or "user" or "fav" or "pool" or "parent" or "source" or "is" or "has"
            or "tagcount" or "gentags" or "arttags" or "chartags" or "copytags" or "metatags" or "upvote" or "downvote" or "ordfav" or "search" or "vote";
    }
}
