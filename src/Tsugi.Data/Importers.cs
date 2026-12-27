using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>What an import found: searches to review, and links that were skipped with the reason.</summary>
public sealed class ImportResult
{
    public List<ImportedSearch> Searches { get; } = new();
    public List<(string what, string why)> Skipped { get; } = new();
}

/// <summary>Reads searches from Firefox bookmarks (HTML or JSON backup), a Boorusama backup, and your Danbooru saved searches.</summary>
public static class Importers
{
    /// <summary>Picks the reader from the file's contents.</summary>
    public static ImportResult FromFile(string path)
    {
        string text = File.ReadAllText(path);
        string t = text.TrimStart();
        if (t.StartsWith("<!DOCTYPE NETSCAPE-Bookmark-file", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<", StringComparison.Ordinal)) return FirefoxHtml(text);
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out _) && (root.TryGetProperty("exportVersion", out _) || root.TryGetProperty("version", out _))) return Boorusama(root);
        if (root.ValueKind == JsonValueKind.Object && (root.TryGetProperty("children", out _) || root.Str("type") == "text/x-moz-place-container")) return FirefoxJson(root);
        throw new InvalidDataException("This file isn't a Firefox bookmarks export or a Boorusama backup Tsugi knows.");
    }

    private static readonly Regex Anchor = new(@"<A\s+[^>]*HREF=""([^""]*)""[^>]*>(.*?)</A>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Folder = new(@"<H3[^>]*>(.*?)</H3>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Firefox's "Export Bookmarks to HTML" (or one folder of it). Each link's folder becomes a label.</summary>
    public static ImportResult FirefoxHtml(string html)
    {
        var res = new ImportResult();
        // walk folders and links in order, tracking the folder path by <DL> depth
        var tokens = new Regex(@"<H3[^>]*>.*?</H3>|<A\s[^>]*>.*?</A>|<DL>|</DL>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var path = new List<string>();
        string? pendingFolder = null;
        foreach (Match m in tokens.Matches(html))
        {
            string tok = m.Value;
            if (tok.StartsWith("<H3", StringComparison.OrdinalIgnoreCase)) { pendingFolder = WebUtility.HtmlDecode(Folder.Match(tok).Groups[1].Value).Trim(); continue; }
            if (tok.Equals("<DL>", StringComparison.OrdinalIgnoreCase)) { path.Add(pendingFolder ?? ""); pendingFolder = null; continue; }
            if (tok.Equals("</DL>", StringComparison.OrdinalIgnoreCase)) { if (path.Count > 0) path.RemoveAt(path.Count - 1); continue; }
            var a = Anchor.Match(tok);
            if (!a.Success) continue;
            string url = WebUtility.HtmlDecode(a.Groups[1].Value), title = WebUtility.HtmlDecode(a.Groups[2].Value).Trim();
            AddLink(res, url, title, path.LastOrDefault(p => p.Length > 0));
        }
        return res;
    }

    /// <summary>Firefox's bookmarks backup (.json).</summary>
    public static ImportResult FirefoxJson(JsonElement root)
    {
        var res = new ImportResult();
        void Walk(JsonElement e, string? folder)
        {
            string type = e.Str("type");
            if (type == "text/x-moz-place" && e.Str("uri") is { Length: > 0 } uri) AddLink(res, uri, e.Str("title"), folder);
            if (e.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array)
            {
                string? f = type == "text/x-moz-place-container" && e.Str("title") is { Length: > 0 } t ? t : folder;
                foreach (var c in ch.EnumerateArray()) Walk(c, f);
            }
        }
        Walk(root, null);
        return res;
    }

    private static void AddLink(ImportResult res, string url, string title, string? folder)
    {
        var s = SearchText.FromUrl(Mirror(url));
        if (s is null)
        {
            if (SearchText.IsOtherBooru(url)) res.Skipped.Add((url, $"{HostOf(url)} isn't one of Tsugi's sites yet"));
            else if (url.Contains("danbooru.donmai.us") || url.Contains("gelbooru.com") || url.Contains("zerochan.net") || url.Contains("yande.re")) res.Skipped.Add((url, "not a search (a post, wiki or other page)"));
            return;            // anything else isn't a booru link at all: left out silently
        }
        if (s.Tags.Count == 0 && s.Unknown.Count == 0) { res.Skipped.Add((url, "the link has no tags")); return; }
        s.Source = "Firefox bookmark";
        s.Title = title;
        if (!string.IsNullOrEmpty(folder)) s.Labels.Add(folder);
        res.Searches.Add(s);
    }

    /// <summary>Danbooru's other addresses (mirrors like kagamihara.donmai.us) are Danbooru.</summary>
    private static string Mirror(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        string h = u.Host.ToLowerInvariant();
        if (h.EndsWith(".donmai.us") && h is not "danbooru.donmai.us" and not "safebooru.donmai.us")
            return new UriBuilder(u) { Host = "danbooru.donmai.us" }.Uri.ToString();
        return url;
    }

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    /// <summary>
    /// A Boorusama backup: favourite tags ({"name": "...", "labels": [...]}) and, in newer backups, saved searches
    /// ({"query": "...", "labels": [...]}). Boorusama searches Danbooru-style sites, so they're read as Danbooru searches.
    /// </summary>
    public static ImportResult Boorusama(JsonElement root)
    {
        var res = new ImportResult();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return res;
        foreach (var e in data.EnumerateArray())
        {
            string q = e.Str("query") is { Length: > 0 } qq ? qq : e.Str("name");
            if (q.Trim().Length == 0) continue;
            var s = SearchText.Parse(q, Site.Danbooru);
            s.Source = "Boorusama backup";
            s.Title = q;
            if (e.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Array)
                foreach (var x in l.EnumerateArray()) if (x.GetString() is { Length: > 0 } lab) s.Labels.Add(lab);
            res.Searches.Add(s);
        }
        return res;
    }

    /// <summary>Your saved searches on Danbooru (needs your sign-in). Labels are offered as categories.</summary>
    public static async Task<ImportResult> DanbooruSaved(SiteClients sites, CancellationToken ct)
    {
        var res = new ImportResult();
        foreach (var r in await sites[Site.Danbooru].SavedSearchesAsync(ct))
        {
            var s = SearchText.Parse(r.Query, Site.Danbooru);
            s.Source = "Danbooru saved search";
            s.Title = r.Query;
            s.Labels.AddRange(r.Labels);
            res.Searches.Add(s);
        }
        return res;
    }
}
