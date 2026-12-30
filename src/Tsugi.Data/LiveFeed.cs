using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>How one site is doing in a live search, for its chip in the site strip.</summary>
public sealed class StreamStatus
{
    public Site Site { get; init; }
    public string Query { get; init; } = "";
    public int Loaded { get; set; }
    public int? Total { get; set; }
    public int Hidden { get; set; }
    public bool Loading { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }
    public bool RateLimited { get; set; }
}

/// <summary>
/// A search straight from the sites (an unsaved search, or a saved tag too big to index). Each site query is a stream of pages,
/// newest first; "load more" fetches from whichever stream's oldest loaded post is newest, so the blend stays in date order:
/// <see cref="Ready"/> holds only posts no unloaded post could come before.
/// </summary>
public sealed class LiveFeed
{
    private sealed class Stream
    {
        public Site Site; public string Query = ""; public string? Cursor; public bool Started;
        public List<Post> Posts = new(); public StreamStatus Status = null!;
        public DateTime Oldest => Posts.Count == 0 ? DateTime.MaxValue : Posts[^1].CreatedUtc;
    }

    private readonly SiteClients _sites;
    private readonly List<Stream> _streams = new();
    public IReadOnlyList<StreamStatus> Status => _streams.Select(s => s.Status).ToList();
    public event Action? Changed;

    public LiveFeed(SiteClients sites, IEnumerable<(Site site, string query)> queries)
    {
        _sites = sites;
        foreach (var (site, q) in queries)
            _streams.Add(new Stream { Site = site, Query = q, Status = new StreamStatus { Site = site, Query = q } });
    }

    /// <summary>Keep each site's own order (favourites, newest favourite first) instead of date order.</summary>
    public bool KeepOrder { get; init; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _order = new();
    /// <summary>A post's place in its site's list (0 = first), when the order is kept.</summary>
    public long? OrderOf(string key) => _order.TryGetValue(key, out long o) ? o : null;

    public bool AllDone => _streams.All(s => s.Status.Done || s.Status.Error is not null);

    /// <summary>Every post loaded so far (all sites).</summary>
    public List<Post> All() => _streams.SelectMany(s => s.Posts).ToList();

    /// <summary>The posts that can be shown in date order: those no site still has unloaded posts newer than.</summary>
    public List<Post> Ready()
    {
        if (KeepOrder) return All();
        var open = _streams.Where(s => !s.Status.Done && s.Status.Error is null).ToList();
        DateTime floor = open.Count == 0 ? DateTime.MinValue : open.Min(s => s.Started ? s.Oldest : DateTime.MaxValue);
        if (floor == DateTime.MaxValue) floor = DateTime.MinValue;
        return _streams.SelectMany(s => s.Posts).Where(p => p.CreatedUtc >= floor || floor == DateTime.MinValue).ToList();
    }

    /// <summary>Starts every site (first page each, side by side).</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await Task.WhenAll(_streams.Select(s => LoadAsync(s, ct))).ConfigureAwait(false);
        _ = Task.Run(async () =>
        {
            foreach (var s in _streams)
            {
                try { s.Status.Total = await _sites[s.Site].CountAsync(s.Query, ct).ConfigureAwait(false); Changed?.Invoke(); } catch { }
            }
        }, ct);
    }

    /// <summary>Loads the next page from the stream that's furthest behind (its oldest post is newest). False when nothing's left.</summary>
    public async Task<bool> MoreAsync(CancellationToken ct)
    {
        var open = _streams.Where(s => !s.Status.Done && s.Status.Error is null).ToList();
        if (open.Count == 0) return false;
        var next = open.OrderByDescending(s => s.Oldest).First();
        await LoadAsync(next, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Loads more until at least <paramref name="want"/> posts are ready (or everything is loaded).</summary>
    public async Task FillAsync(int want, CancellationToken ct)
    {
        while (Ready().Count < want && !AllDone && !ct.IsCancellationRequested)
            if (!await MoreAsync(ct).ConfigureAwait(false)) break;
    }

    /// <summary>Loads everything (for "add all N results to a queue"), reporting how many are loaded.</summary>
    public async Task LoadAllAsync(Action<int> progress, CancellationToken ct)
    {
        while (!AllDone)
        {
            ct.ThrowIfCancellationRequested();
            await Task.WhenAll(_streams.Where(s => !s.Status.Done && s.Status.Error is null).Select(s => LoadAsync(s, ct))).ConfigureAwait(false);
            progress(_streams.Sum(s => s.Posts.Count));
        }
    }

    private async Task LoadAsync(Stream s, CancellationToken ct)
    {
        if (s.Status.Loading || s.Status.Done) return;
        s.Status.Loading = true; Changed?.Invoke();
        try
        {
            var page = await _sites[s.Site].SearchAsync(s.Query, s.Started ? s.Cursor : null, ct).ConfigureAwait(false);
            s.Started = true;
            if (KeepOrder)
            {
                foreach (var p in page.Posts) _order.TryAdd(p.Key, s.Posts.Count + page.Posts.IndexOf(p));
                s.Posts.AddRange(page.Posts);
            }
            else
            {
                s.Posts.AddRange(page.Posts.OrderByDescending(p => p.CreatedUtc));
                s.Posts.Sort((a, b) => b.CreatedUtc.CompareTo(a.CreatedUtc));
            }
            s.Cursor = page.Next;
            s.Status.Loaded = s.Posts.Count;
            s.Status.Hidden += page.Hidden;
            if (page.Total is int t) s.Status.Total = t;
            s.Status.Done = page.Next is null;
            s.Status.RateLimited = false;
        }
        catch (OperationCanceledException) { }
        catch (SiteException e) { s.Status.Error = e.Message; s.Status.RateLimited = e.RateLimited; s.Started = true; }
        catch (Exception e) { s.Status.Error = e.Message; s.Started = true; }
        finally { s.Status.Loading = false; Changed?.Invoke(); }
    }
}
