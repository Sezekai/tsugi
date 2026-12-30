using System.Diagnostics;
using System.Security.Cryptography;
using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>A file being downloaded right now: for the per-file rows under the progress bar.</summary>
public sealed class ActiveFile
{
    public long Queue { get; init; }
    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public long Bytes;
    public long Total;
}

/// <summary>What you already have and what Tsugi downloaded, used to skip queue items.</summary>
public interface IHaveFiles
{
    /// <summary>The path of a file you already have for this post (by MD5 or post number), or null.</summary>
    string? Owned(Post p);
    string? Downloaded(Post p);
    void Remember(Post p, string path);
}

/// <summary>
/// Downloads queues: each item's original under the site's own Save As name, never overwriting (a taken name gets " (2)"), three
/// files at a time and at most two from one site. Items you already have are skipped, with which file and why. The full progress
/// display: items, bytes, speed, elapsed and time left. Stop keeps finished files; partial files are removed.
/// </summary>
public sealed class Downloader
{
    private readonly Db _db;
    private readonly SiteClients _sites;
    private readonly IHaveFiles _have;
    private readonly object _lock = new();
    private readonly List<long> _queues = new();
    private readonly List<ActiveFile> _active = new();
    private CancellationTokenSource? _cts;
    private readonly Stopwatch _clock = new();
    private long _bytesDone, _bytesKnownTotal;
    private readonly Queue<(double t, long bytes)> _speedSamples = new();

    public int Parallel { get; set; } = 3;
    public int PerSite { get; set; } = 2;
    public bool Running { get; private set; }
    public JobProgress? Progress { get; private set; }
    public IReadOnlyList<ActiveFile> Active { get { lock (_lock) return _active.ToList(); } }
    public IReadOnlyList<long> Queues { get { lock (_lock) return _queues.ToList(); } }
    public long BytesDone => Interlocked.Read(ref _bytesDone);
    public int Downloaded { get; private set; }
    public int Skipped { get; private set; }
    public int Failed { get; private set; }

    public event Action<long, string>? ItemChanged;
    /// <summary>A file was downloaded: the queue, the post and where it went (for the history and favouriting).</summary>
    public event Action<long, Post, string>? ItemDone;
    public event Action? Changed;
    /// <summary>A queue run ended: "Finished: 6 downloaded, 2 skipped, 0 failed · took 2:04".</summary>
    public event Action<string>? Finished;

    public Downloader(Db db, SiteClients sites, IHaveFiles have) { _db = db; _sites = sites; _have = have; }

    /// <summary>Bytes per second over the last few seconds.</summary>
    public double Speed
    {
        get
        {
            lock (_speedSamples)
            {
                if (_speedSamples.Count < 2) return 0;
                var (t0, b0) = _speedSamples.Peek(); var (t1, b1) = _speedSamples.Last();
                return t1 - t0 < 0.5 ? 0 : (b1 - b0) / (t1 - t0);
            }
        }
    }

    /// <summary>Adds queues to the run (they join the end if a run is going).</summary>
    public void Start(IEnumerable<long> queues)
    {
        lock (_lock) foreach (var q in queues) if (!_queues.Contains(q)) _queues.Add(q);
        Changed?.Invoke();
        if (Running) { RecountTotal(); return; }
        Running = true;
        _cts = new CancellationTokenSource();
        _clock.Restart(); _bytesDone = 0; Downloaded = Skipped = Failed = 0;
        lock (_speedSamples) _speedSamples.Clear();
        Progress = new JobProgress("Downloading", 0);
        RecountTotal();
        _ = Task.Run(() => RunAsync(_cts.Token));
    }

    private void RecountTotal()
    {
        int n = 0;
        foreach (var q in Queues) n += _db.QueueItems(q).Count(i => i.State is ItemState.Queued or ItemState.Downloading);
        if (Progress is not null) Progress.Total = Progress.Done + n;
    }

    /// <summary>Stops the current files and empties the run. Finished files are kept.</summary>
    public void Stop() { lock (_lock) _queues.Clear(); _cts?.Cancel(); }

    public long BytesTotalKnown => Interlocked.Read(ref _bytesKnownTotal);

    private async Task RunAsync(CancellationToken ct)
    {
        var bySite = new Dictionary<Site, int>();
        var tasks = new List<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                QueueItem? next = null;
                lock (_lock)
                {
                    foreach (var q in _queues.ToList())
                    {
                        // only the waiting items, a few at a time (a big queue isn't read whole for every file)
                        var items = _db.NextQueued(q, 64);
                        if (items.Count == 0 && !_active.Any(a => a.Queue == q)) { _queues.Remove(q); continue; }
                        next = items.FirstOrDefault(i => bySite.GetValueOrDefault(i.Post.Site) < PerSite && !_active.Any(a => a.Queue == i.Queue && a.Key == i.Key));
                        if (next is not null) break;
                    }
                }
                tasks.RemoveAll(t => t.IsCompleted);
                if (next is null)
                {
                    if (tasks.Count == 0 && Queues.Count == 0) break;
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    continue;
                }
                if (tasks.Count >= Parallel) { await Task.WhenAny(tasks).ConfigureAwait(false); continue; }
                var item = next;
                var af = new ActiveFile { Queue = item.Queue, Key = item.Key, Name = item.Post.Id.ToString() };
                lock (_lock) { _active.Add(af); bySite[item.Post.Site] = bySite.GetValueOrDefault(item.Post.Site) + 1; }
                _db.SetItem(item.Queue, item.Key, ItemState.Downloading, "");
                ItemChanged?.Invoke(item.Queue, item.Key);
                tasks.Add(Task.Run(async () =>
                {
                    try { await OneAsync(item, af, ct).ConfigureAwait(false); }
                    finally
                    {
                        lock (_lock) { _active.Remove(af); bySite[item.Post.Site]--; }
                        Progress?.Step();
                        ItemChanged?.Invoke(item.Queue, item.Key);
                        Changed?.Invoke();
                    }
                }, ct));
            }
            await Task.WhenAll(tasks.Where(t => !t.IsCompleted).Select(t => t.ContinueWith(_ => { }))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            // anything left marked as downloading goes back to waiting
            _db.ResetDownloading();
            Running = false;
            Progress?.Finish();
            string took = Human.Clock(_clock.Elapsed.TotalSeconds);
            string summary = $"Finished: {Downloaded:N0} downloaded, {Skipped:N0} skipped, {Failed:N0} failed · {Human.Size(BytesDone)} · took {took}";
            if (ct.IsCancellationRequested) summary = "Stopped. " + summary;
            AppLog.Info(summary);
            Finished?.Invoke(summary);
            Changed?.Invoke();
        }
    }

    private async Task OneAsync(QueueItem item, ActiveFile af, CancellationToken ct)
    {
        var p = item.Post;
        try
        {
            if (_have.Owned(p) is { } own) { Skip(item, $"You already have it: {own}"); return; }
            if (_have.Downloaded(p) is { } dl) { Skip(item, $"Already downloaded: {dl}"); return; }
            if (p.FileUrl.Length == 0 || (p.Site == Site.Zerochan && p.FileSize == 0)) p = await _sites[p.Site].DetailsAsync(p, ct).ConfigureAwait(false);
            if (_have.Owned(p) is { } own2) { Skip(item, $"You already have it: {own2}"); return; }
            var queue = QueueOf(item.Queue);
            string folder = queue?.Folder is { Length: > 0 } f ? f : Path.Combine(AppPaths.Root, "Downloads", FileNames.Safe(queue?.Name ?? "Queue"));
            if (!Directory.Exists(folder))
            {
                try { Directory.CreateDirectory(folder); }
                catch (Exception e) { Fail(item, p, $"The folder {folder} couldn't be made ({e.Message}). If it's on a drive that isn't connected, connect it and retry."); return; }
            }
            try { p = await _sites[p.Site].ForSavingAsync(p, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { }
            string name = FileNames.WebName(p);
            // a set downloaded in order: numbered so the files sort in the set's order
            if (item.Seq > 0) name = item.Seq.ToString().PadLeft(item.SeqWidth, '0') + " " + name;
            af.Name = name;
            string path = FileNames.Free(folder, name);
            await DownloadFileAsync(p, path, af, ct).ConfigureAwait(false);
            _have.Remember(p, path);
            _db.AddDownload(p, path);
            _db.SetItem(item.Queue, item.Key, ItemState.Done, path != Path.Combine(folder, name) ? $"Saved as {Path.GetFileName(path)} (the name was taken)" : "", path, p);
            Downloaded++;
            try { ItemDone?.Invoke(item.Queue, p, path); } catch { }
        }
        catch (OperationCanceledException) { _db.SetItem(item.Queue, item.Key, ItemState.Queued, ""); }
        catch (Exception e) { Fail(item, p, e.Message); }
    }

    private readonly Dictionary<long, (QueueInfo? q, DateTime at)> _queueInfo = new();
    /// <summary>A queue's name and folder, read once a minute at most (counting a big queue's items isn't free).</summary>
    private QueueInfo? QueueOf(long id)
    {
        lock (_queueInfo)
        {
            if (_queueInfo.TryGetValue(id, out var c) && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(1)) return c.q;
            var q = _db.Queue(id);
            _queueInfo[id] = (q, DateTime.UtcNow);
            return q;
        }
    }

    private void Skip(QueueItem item, string why) { _db.SetItem(item.Queue, item.Key, ItemState.Skipped, why); Skipped++; }
    private void Fail(QueueItem item, Post p, string why) { _db.SetItem(item.Queue, item.Key, ItemState.Failed, why, "", p); Failed++; AppLog.Warn($"{Sites.Name(p.Site)} {p.Id}: {why}"); }

    /// <summary>Downloads a post's original to <paramref name="path"/> (via a .part file), checking its size and MD5.</summary>
    public async Task DownloadFileAsync(Post p, string path, ActiveFile? af, CancellationToken ct)
    {
        string url = p.DownloadUrl;
        if (url.Length == 0) throw new InvalidOperationException("The site gave no address for the original file.");
        string part = path + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd(Net.UserAgent(p.Site == Site.Zerochan ? AccountsUser(p.Site) : null));
                req.Headers.Referrer = new Uri(Sites.PostPage(p.Site, p.Id));
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var resp = await Net.Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if ((int)resp.StatusCode == 404 && p.Site == Site.Zerochan && url.EndsWith(".jpg"))
                {
                    url = url[..^4] + ".png";     // Zerochan originals are PNG or JPEG
                    continue;
                }
                if ((int)resp.StatusCode == 429) { await Task.Delay(5000 * attempt, ct).ConfigureAwait(false); continue; }
                if (!resp.IsSuccessStatusCode) throw new IOException($"{Sites.Name(p.Site)} answered {(int)resp.StatusCode} for the file.");
                long total = resp.Content.Headers.ContentLength ?? p.FileSize;
                if (af is not null) { af.Total = total; Interlocked.Add(ref _bytesKnownTotal, total); }
                using (var src = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[1 << 16];
                    var stall = Stopwatch.StartNew();
                    int n;
                    while ((n = await ReadWithTimeout(src, buf, cts, TimeSpan.FromSeconds(60)).ConfigureAwait(false)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                        if (af is not null) Interlocked.Add(ref af.Bytes, n);
                        long b = Interlocked.Add(ref _bytesDone, n);
                        Sample(b);
                    }
                }
                long got = new FileInfo(part).Length;
                if (total > 0 && got != total) throw new IOException($"The download stopped early ({Human.Size(got)} of {Human.Size(total)}).");
                // the MD5 matches the site's, unless it's a converted video (ugoira) whose MD5 is the zip's
                if (p.Md5.Length == 32 && p.VideoUrl.Length == 0 && !url.Contains("/sample/") && p.Site != Site.Zerochan)
                {
                    string h = await Md5Async(part, ct).ConfigureAwait(false);
                    if (!h.Equals(p.Md5, StringComparison.OrdinalIgnoreCase)) throw new IOException("The file that arrived isn't the one the site lists (its MD5 is different), so it wasn't kept.");
                }
                if (File.Exists(path)) path = FileNames.Free(Path.GetDirectoryName(path)!, Path.GetFileName(path));
                File.Move(part, path);
                return;
            }
            catch (OperationCanceledException) { TryDelete(part); throw; }
            catch (Exception e)
            {
                last = e;
                TryDelete(part);
                if (af is not null) { Interlocked.Add(ref _bytesDone, -Interlocked.Exchange(ref af.Bytes, 0)); }
                if (attempt < 3) await Task.Delay(1500 * attempt, ct).ConfigureAwait(false);
            }
        }
        throw last ?? new IOException("The download failed.");
    }

    public Func<Site, string?>? UserFor { get; set; }
    private string? AccountsUser(Site s) => UserFor?.Invoke(s);

    private static async Task<int> ReadWithTimeout(Stream s, byte[] buf, CancellationTokenSource cts, TimeSpan timeout)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        t.CancelAfter(timeout);
        try { return await s.ReadAsync(buf, t.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested) { throw new IOException($"Nothing arrived for {timeout.TotalSeconds:0} s, so the download was given up."); }
    }

    private void Sample(long bytes)
    {
        double t = _clock.Elapsed.TotalSeconds;
        lock (_speedSamples)
        {
            if (_speedSamples.Count > 0 && t - _speedSamples.Last().t < 0.25) return;
            _speedSamples.Enqueue((t, bytes));
            while (_speedSamples.Count > 2 && t - _speedSamples.Peek().t > 5) _speedSamples.Dequeue();
        }
    }

    public static async Task<string> Md5Async(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        var h = await MD5.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(h).ToLowerInvariant();
    }

    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
}
