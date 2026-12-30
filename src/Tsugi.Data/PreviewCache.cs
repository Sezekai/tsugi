using System.Collections.Concurrent;
using Tsugi.Core;

namespace Tsugi.Data;

/// <summary>
/// Thumbnails: each post's small preview, downloaded once into Cache\thumbs (safe to clear; it's fetched again when needed). Newest
/// requests go first so what's on screen comes before what scrolled past; at most a few at a time from each site.
/// </summary>
public sealed class PreviewCache
{
    private readonly ConcurrentDictionary<string, Task<string?>> _inflight = new();
    private readonly Dictionary<Site, SemaphoreSlim> _perSite = Sites.All.ToDictionary(s => s, _ => new SemaphoreSlim(4));
    public string Dir { get; private set; }

    public PreviewCache(string cacheRoot) { Dir = Path.Combine(cacheRoot, "thumbs"); }
    public void MoveTo(string cacheRoot) => Dir = Path.Combine(cacheRoot, "thumbs");

    public string PathFor(Post p)
    {
        string ext = Post.ExtOf(p.PreviewUrl, "jpg");
        if (ext.Length > 5) ext = "jpg";
        return Path.Combine(Dir, ((int)p.Site).ToString(), (p.Id & 0xff).ToString("x2"), $"{p.Id}.{ext}");
    }

    /// <summary>The preview's file if it's already here, else null (without fetching).</summary>
    public string? Have(Post p) { string f = PathFor(p); return File.Exists(f) ? f : null; }

    /// <summary>The preview's file, fetching it if needed. Null when it can't be had.</summary>
    public Task<string?> GetAsync(Post p, CancellationToken ct)
    {
        string f = PathFor(p);
        if (File.Exists(f)) return Task.FromResult<string?>(f);
        if (p.PreviewUrl.Length == 0) return Task.FromResult<string?>(null);
        return _inflight.GetOrAdd(f, _ => FetchAsync(p, f, ct).ContinueWith(t => { _inflight.TryRemove(f, out Task<string?>? _); return t.IsCompletedSuccessfully ? t.Result : null; }));
    }

    private async Task<string?> FetchAsync(Post p, string f, CancellationToken ct)
    {
        var gate = _perSite[p.Site];
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(f)) return f;
            using var req = new HttpRequestMessage(HttpMethod.Get, p.PreviewUrl);
            req.Headers.UserAgent.ParseAdd(Net.UserAgent());
            req.Headers.Referrer = new Uri(Sites.Home(p.Site) + "/");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await Net.Client.SendAsync(req, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            string tmp = f + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, cts.Token).ConfigureAwait(false);
            File.Move(tmp, f, overwrite: true);
            return f;
        }
        catch { return null; }
        finally { gate.Release(); }
    }

    public long Size()
    {
        if (!Directory.Exists(Dir)) return 0;
        long n = 0;
        foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories)) { try { n += new FileInfo(f).Length; } catch { } }
        return n;
    }

    public void Clear() { try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch (Exception e) { AppLog.Warn("Some thumbnails couldn't be cleared: " + e.Message); } }
}
