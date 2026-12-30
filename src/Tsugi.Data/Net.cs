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
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTime.UtcNow;
            if (_next > now) await Task.Delay(_next - now, ct).ConfigureAwait(false);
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
        using var resp = await c.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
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

    /// <summary>
    /// A picture's width and height from its first bytes (JPEG, PNG, GIF or WebP), for sites whose lists don't say.
    /// Reads from the picture servers, not the site's API, so it doesn't wait in the site's line.
    /// </summary>
    public static async Task<(int w, int h)> ImageSizeAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(UserAgent());
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 65535);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return (0, 0);
        await using var st = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        var buf = new byte[65536]; int n = 0, r;
        while (n < buf.Length && (r = await st.ReadAsync(buf.AsMemory(n), cts.Token).ConfigureAwait(false)) > 0) n += r;
        return SizeOf(buf.AsSpan(0, n));
    }

    public static (int w, int h) SizeOf(ReadOnlySpan<byte> b)
    {
        if (b.Length > 24 && b[0] == 0x89 && b[1] == (byte)'P') return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        if (b.Length > 10 && b[0] == (byte)'G' && b[1] == (byte)'I') return (b[6] | (b[7] << 8), b[8] | (b[9] << 8));
        if (b.Length > 30 && b[0] == (byte)'R' && b[8] == (byte)'W' && b[12] == (byte)'V' && b[15] == (byte)'8')
        {
            if (b[15 - 0] == (byte)'8' && b[14] == (byte)'P' && b[11] == (byte)'P') { }
            if (b[15] == (byte)'8' && b[12..16].SequenceEqual("VP8X"u8)) return (1 + (b[24] | (b[25] << 8) | (b[26] << 16)), 1 + (b[27] | (b[28] << 8) | (b[29] << 16)));
            if (b[12..16].SequenceEqual("VP8 "u8)) return ((b[26] | (b[27] << 8)) & 0x3fff, (b[28] | (b[29] << 8)) & 0x3fff);
            if (b[12..16].SequenceEqual("VP8L"u8)) { int bits = b[21] | (b[22] << 8) | (b[23] << 16) | (b[24] << 24); return ((bits & 0x3fff) + 1, ((bits >> 14) & 0x3fff) + 1); }
        }
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                byte m = b[i + 1];
                if (m == 0xFF) { i++; continue; }
                int len = (b[i + 2] << 8) | b[i + 3];
                if (m is >= 0xC0 and <= 0xCF && m is not 0xC4 and not 0xC8 and not 0xCC)
                    return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + len;
            }
        }
        return (0, 0);
    }

    /// <summary>Gets text from a site, waiting its turn, retrying network hiccups and "busy" answers with growing waits.</summary>
    public static async Task<string> GetTextAsync(Site site, string url, CancellationToken ct, string? userAgent = null, Action<HttpRequestMessage>? configure = null, int tries = 4)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= tries; attempt++)
        {
            await Gates[site].WaitAsync(ct).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(userAgent ?? UserAgent());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            configure?.Invoke(req);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(45));
                using var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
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
                    string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    if (body.TrimStart().StartsWith("{")) return body;
                }
                if (code >= 500) { last = new SiteException(site, $"{Sites.Name(site)} had a problem ({code})."); await Task.Delay(1500 * attempt, ct).ConfigureAwait(false); continue; }
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (SiteException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                last = e;
                await Task.Delay(1000 * attempt, ct).ConfigureAwait(false);
            }
        }
        throw last as SiteException ?? new SiteException(site, $"{Sites.Name(site)} couldn't be reached: {last?.Message}", inner: last);
    }

    public static async Task<JsonDocument> GetJsonAsync(Site site, string url, CancellationToken ct, string? userAgent = null, Action<HttpRequestMessage>? configure = null)
    {
        string text = await GetTextAsync(site, url, ct, userAgent, configure).ConfigureAwait(false);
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

    /// <summary>TryGetProperty that's safe on anything (a site sometimes sends null where an object belongs) and treats a null
    /// value as missing.</summary>
    public static bool TryProp(this JsonElement e, string name, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    }

    /// <summary>The items of a list, or none when the site sent something else (an error object, null).</summary>
    public static IEnumerable<JsonElement> Items(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : Enumerable.Empty<JsonElement>();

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
