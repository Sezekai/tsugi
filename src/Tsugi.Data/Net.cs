using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Tsugi.Core;

namespace Tsugi.Data;

/// <summary>Why a site request failed, in plain words, and whether trying later might work.</summary>
public sealed class SiteException : Exception
{
    public Site Site { get; }
    public bool RateLimited { get; }
    public bool NeedsSignIn { get; }
    public SiteException(Site site, string message, bool rateLimited = false, bool needsSignIn = false, Exception? inner = null) : base(message, inner)
    { Site = site; RateLimited = rateLimited; NeedsSignIn = needsSignIn; }
}

/// <summary>
/// Keeps requests to one site polite: at most one every <see cref="Interval"/>, waiting in line otherwise, and backing off after
/// the site says it's busy (429). Shared by everything that talks to that site (searches, the index, downloads' info lookups).
/// </summary>
public sealed class RateGate
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DateTime _next = DateTime.MinValue;
    public TimeSpan Interval { get; set; }
    /// <summary>When the site last asked Tsugi to slow down, for the site strip.</summary>
    public DateTime? BusyUntil { get; private set; }

    public RateGate(TimeSpan interval) { Interval = interval; }

    public async Task WaitAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var now = DateTime.UtcNow;
            if (_next > now) await Task.Delay(_next - now, ct);
            _next = DateTime.UtcNow + Interval;
        }
        finally { _lock.Release(); }
    }

    public void Busy(TimeSpan wait)
    {
        var until = DateTime.UtcNow + wait;
        if (until > _next) _next = until;
        BusyUntil = until;
    }
}

/// <summary>The HTTP side shared by the site modules: one client, Tsugi's user agent, retries and polite pacing.</summary>
public static class Net
{
    public static string Version { get; set; } = "1.0";
    /// <summary>"Tsugi/1.0 (by Sezekai)": sites ask for a clear user agent; Zerochan needs the user name in it.</summary>
    public static string UserAgent(string? user = null) => $"Tsugi/{Version} (by {(string.IsNullOrWhiteSpace(user) ? "Sezekai" : user.Trim())} on Zerochan; github.com/Sezekai/tsugi)";

    private static readonly CookieContainer Cookies = new();
    public static CookieContainer Jar => Cookies;

    public static readonly HttpClient Client = Make();

    /// <summary>One request outside the shared client, for a site's own web pages (signing in, favouriting): a form or a GET,
    /// with the given cookies (or none, to collect the ones the site sets). Doesn't follow redirects.</summary>
    public static async Task<(int status, string body, CookieCollection cookies)> WebAsync(string url, IEnumerable<KeyValuePair<string, string>>? form, string? cookie, string agent, CancellationToken ct)
    {
        var jar = new CookieContainer();
        using var h = new HttpClientHandler { CookieContainer = jar, UseCookies = cookie is null, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        using var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(30) };
        using var req = new HttpRequestMessage(form is null ? HttpMethod.Get : HttpMethod.Post, url);
        req.Headers.UserAgent.ParseAdd(agent);
        if (cookie is not null) req.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (form is not null) req.Content = new FormUrlEncodedContent(form);
        using var resp = await c.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        return ((int)resp.StatusCode, body, jar.GetCookies(new Uri(url)));
    }

    private static HttpClient Make()
    {
        var h = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            CookieContainer = Cookies,
            UseCookies = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            MaxConnectionsPerServer = 6,
        };
        return new HttpClient(h) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static readonly Dictionary<Site, RateGate> Gates = new()
    {
        [Site.Danbooru] = new RateGate(TimeSpan.FromMilliseconds(600)),
        [Site.Gelbooru] = new RateGate(TimeSpan.FromMilliseconds(700)),
        [Site.Zerochan] = new RateGate(TimeSpan.FromMilliseconds(1300)),
        [Site.Yandere] = new RateGate(TimeSpan.FromMilliseconds(1000)),
    };

    /// <summary>Gets text from a site, waiting its turn, retrying network hiccups and "busy" answers with growing waits.</summary>
    public static async Task<string> GetTextAsync(Site site, string url, CancellationToken ct, string? userAgent = null, Action<HttpRequestMessage>? configure = null, int tries = 4)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= tries; attempt++)
        {
            await Gates[site].WaitAsync(ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(userAgent ?? UserAgent());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            configure?.Invoke(req);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(45));
                using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
                int code = (int)resp.StatusCode;
                if (code == 429 || code == 503)
                {
                    var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * attempt);
                    Gates[site].Busy(wait);
                    last = new SiteException(site, $"{Sites.Name(site)} asked Tsugi to slow down; waiting {wait.TotalSeconds:0} s.", rateLimited: true);
                    continue;
                }
                if (code == 401 || code == 403)
                    throw new SiteException(site, $"{Sites.Name(site)} refused the request ({code}). " + (site == Site.Gelbooru ? "Gelbooru needs your API key and user ID: add them in Settings → Accounts." : "Check your sign-in in Settings → Accounts."), needsSignIn: true);
                if (code == 404) throw new SiteException(site, $"{Sites.Name(site)} has no such page (404).");
                if (code >= 500 && site == Site.Zerochan)
                {
                    // Zerochan often answers a good list with status 500; keep it when the body is the JSON asked for
                    string body = await resp.Content.ReadAsStringAsync(ct);
                    if (body.TrimStart().StartsWith("{")) return body;
                }
                if (code >= 500) { last = new SiteException(site, $"{Sites.Name(site)} had a problem ({code})."); await Task.Delay(1500 * attempt, ct); continue; }
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct);
            }
            catch (SiteException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                last = e;
                await Task.Delay(1000 * attempt, ct);
            }
        }
        throw last as SiteException ?? new SiteException(site, $"{Sites.Name(site)} couldn't be reached: {last?.Message}", inner: last);
    }

    public static async Task<JsonDocument> GetJsonAsync(Site site, string url, CancellationToken ct, string? userAgent = null, Action<HttpRequestMessage>? configure = null)
    {
        string text = await GetTextAsync(site, url, ct, userAgent, configure);
        try { return ParseLenient(text); }
        catch (Exception e) { throw new SiteException(site, $"{Sites.Name(site)} sent something Tsugi couldn't read ({e.Message}).", inner: e); }
    }

    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// Parses JSON that may have junk around it. Zerochan's lists start with a stray "{" and end with a chunk of its web page,
    /// so this finds the first complete object or array that parses.
    /// </summary>
    public static JsonDocument ParseLenient(string text)
    {
        string t = text.TrimStart('\uFEFF');
        try { return JsonDocument.Parse(t, Lenient); } catch (JsonException) { }
        for (int start = 0; start < t.Length && start < 64; start++)
        {
            char c = t[start];
            if (c != '{' && c != '[') continue;
            int end = MatchingEnd(t, start);
            if (end < 0) continue;
            try { return JsonDocument.Parse(t.AsMemory(start, end - start + 1), Lenient); } catch (JsonException) { }
        }
        throw new JsonException("no JSON found");
    }

    private static int MatchingEnd(string s, int start)
    {
        int depth = 0; bool str = false, esc = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (str) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') str = false; continue; }
            if (c == '"') str = true;
            else if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']') { depth--; if (depth == 0) return i; }
        }
        return -1;
    }

    // ---- small JSON helpers that cope with numbers written as strings ----

    public static string Str(this JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => "" };
    }

    public static long Long(this JsonElement e, string name, long fallback = 0) => long.TryParse(e.Str(name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long v) ? v : fallback;
    public static int Int(this JsonElement e, string name, int fallback = 0) => int.TryParse(e.Str(name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : fallback;
    public static int? IntOrNull(this JsonElement e, string name) => int.TryParse(e.Str(name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : null;
    public static long? LongOrNull(this JsonElement e, string name) => long.TryParse(e.Str(name), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long v) ? v : null;
    public static double Dbl(this JsonElement e, string name) => double.TryParse(e.Str(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
    public static bool Bool(this JsonElement e, string name) => e.Str(name) is "true" or "1";

    public static string[] Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public static string Enc(string s) => Uri.EscapeDataString(s);
}
