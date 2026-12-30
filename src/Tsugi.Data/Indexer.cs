using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>What the indexer is doing, for the status bar and the saved-tag list.</summary>
public sealed class IndexJob
{
    public long Search { get; init; }
    public string Name { get; init; } = "";
    public bool Full { get; init; }
    public JobProgress Progress { get; init; } = new("Indexing", 0);
    public int Added { get; set; }
    public List<string> Problems { get; } = new();
}

/// <summary>
/// Keeps saved tags' posts in the local index. The first time, every post's info is fetched (resuming where it stopped if Tsugi
/// was closed); after that only posts newer than the newest known are fetched; a full refresh (scores and tags change) runs
/// weekly. Jobs run one at a time in a queue, in the background, with the full progress display.
/// </summary>
public sealed class Indexer
{
    private readonly Db _db;
    private readonly SiteClients _sites;
    private readonly object _lock = new();
    private readonly LinkedList<(long search, bool full)> _queue = new();
    private CancellationTokenSource? _cts;
    private bool _running, _paused;

    /// <summary>Posts on one site above which a saved tag is kept live-only (changeable in Settings).</summary>
    public int LiveOnlyAbove { get; set; } = 20000;
    public IndexJob? Current { get; private set; }
    public int Waiting { get { lock (_lock) return _queue.Count; } }
    public bool Paused => _paused;

    public event Action<IndexJob>? Finished;
    public event Action? Changed;
    /// <summary>Posts found by a saved tag's first index: they were there before you saved it, so they don't count as new.</summary>
    public event Action<IReadOnlyList<Post>>? FirstFound;
    /// <summary>Whether a site can be searched now (Gelbooru needs its key, Zerochan your user name). Others are skipped quietly.</summary>
    public Func<Site, bool>? SiteUsable { get; set; }

    public Indexer(Db db, SiteClients sites) { _db = db; _sites = sites; }

    /// <summary>Adds a saved tag to the queue (no-op if it's already waiting). <paramref name="full"/>: fetch everything again.</summary>
    public void Enqueue(long search, bool full = false, bool first = false)
    {
        lock (_lock)
        {
            var existing = _queue.FirstOrDefault(x => x.search == search);
            if (existing.search == search && (!full || existing.full)) return;
            if (existing.search == search) _queue.Remove(existing);
            if (first) _queue.AddFirst((search, full)); else _queue.AddLast((search, full));
        }
        Changed?.Invoke();
        Pump();
    }

    public bool IsBusyWith(long search) { lock (_lock) return Current?.Search == search || _queue.Any(x => x.search == search); }

    /// <summary>Stops the current job and empties the queue. What's been indexed is kept, and a first index carries on next time.</summary>
    public void Stop()
    {
        lock (_lock) _queue.Clear();
        _cts?.Cancel();
        Changed?.Invoke();
    }

    public void Pause() { _paused = true; _cts?.Cancel(); Changed?.Invoke(); }
    public void Resume() { _paused = false; Changed?.Invoke(); Pump(); }

    private void Pump()
    {
        (long search, bool full) next;
        lock (_lock)
        {
            if (_running || _paused || _queue.Count == 0) return;
            next = _queue.First!.Value; _queue.RemoveFirst();
            _running = true;
        }
        _ = Task.Run(async () =>
        {
            try { await Run(next.search, next.full).ConfigureAwait(false); }
            catch (Exception e) { AppLog.Error($"Indexing {Current?.Name ?? "a saved tag"} stopped: {e.Message} (the others carry on)."); AppLog.Crash(e, "indexing"); }
            finally
            {
                lock (_lock) _running = false;
                Current = null;
                Changed?.Invoke();
                Pump();
            }
        });
    }

    private async Task Run(long searchId, bool full)
    {
        var search = _db.Searches().FirstOrDefault(s => s.Id == searchId);
        if (search is null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var job = new IndexJob { Search = searchId, Name = search.Name, Full = full, Progress = new JobProgress($"Indexing {search.Name}", 0) };
        Current = job;
        Changed?.Invoke();

        var work = new List<(Site site, string query)>();
        foreach (var s in search.ActiveSites) foreach (var q in search.SiteQueries(s)) work.Add((s, q));
        _db.PruneStates(searchId, work);
        work = work.Where(w => SiteUsable?.Invoke(w.site) != false).ToList();
        var states = _db.States(searchId).ToDictionary(x => (x.Site, x.Query));

        // how much there is (sites that can say), so the bar has a total
        int total = 0;
        foreach (var (site, q) in work)
        {
            states.TryGetValue((site, q), out var st);
            int? n = st?.Total;
            if (n is null || full || st is null || !st.Complete)
            {
                try { n = await _sites[site].CountAsync(q, ct).ConfigureAwait(false); } catch (OperationCanceledException) { throw; } catch { n = null; }
            }
            if (n is int c && c > LiveOnlyAbove && !search.LiveOnly)
            {
                search.LiveOnly = true;
                _db.SaveSearch(search);
                AppLog.Info($"{search.Name}: {Sites.Name(site)} has {c:N0} posts, more than {LiveOnlyAbove:N0}, so this saved tag works live instead of being indexed.");
                job.Problems.Add($"Kept live-only: {Sites.Name(site)} has {c:N0} posts.");
                job.Progress.Finish();
                Finished?.Invoke(job);
                return;
            }
            bool fresh = st is null || !st.Complete || full;
            if (n is int c2) total += fresh ? Math.Max(0, c2 - (st is not null && !full ? _db.CountInSearch(searchId) / Math.Max(1, work.Count) : 0)) : 50;
        }
        job.Progress.Total = total;

        try
        {
            foreach (var (site, q) in work)
            {
                ct.ThrowIfCancellationRequested();
                states.TryGetValue((site, q), out var st);
                try
                {
                    if (st is null || !st.Complete || full) await IndexAll(search, site, q, st, full, job, ct).ConfigureAwait(false);
                    else await IndexNew(search, site, q, st, job, ct).ConfigureAwait(false);
                }
                catch (SiteException e)
                {
                    job.Problems.Add($"{Sites.Name(site)}: {e.Message}");
                    AppLog.Warn($"{search.Name} on {Sites.Name(site)}: {e.Message}");
                }
            }
        }
        catch (OperationCanceledException) { AppLog.Info($"Indexing {search.Name} was stopped; what's done is kept and it carries on next time."); }
        job.Progress.Finish();
        if (job.Added > 0) AppLog.Info($"{search.Name}: {job.Added:N0} new posts indexed.");
        Finished?.Invoke(job);
    }

    /// <summary>Every post, page by page from the newest, resuming at the saved place.</summary>
    private async Task IndexAll(SavedSearch search, Site site, string q, IndexState? st, bool full, IndexJob job, CancellationToken ct)
    {
        var client = _sites[site];
        string? cursor = full ? null : st?.Cursor;
        long newest = full ? 0 : st?.Newest ?? 0;
        var startedFull = DateTime.UtcNow;
        int? total = st?.Total;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            job.Progress.Current = $"{Sites.Name(site)} · {q}";
            var page = await client.SearchAsync(q, cursor, ct).ConfigureAwait(false);
            if (page.Total is int t) total = t;
            if (page.Posts.Count > 0)
            {
                int added = _db.AddToSearch(search.Id, page.Posts);
                job.Added += added;
                if (st is null || (!st.Complete && !full)) FirstFound?.Invoke(page.Posts);
                newest = Math.Max(newest, page.Posts.Max(p => p.Id));
            }
            job.Progress.Step(page.Posts.Count + page.Hidden);
            cursor = page.Next;
            bool done = cursor is null;
            _db.SaveState(new IndexState(search.Id, site, q, newest, cursor, done, DateTime.UtcNow, done ? startedFull : st?.LastFull, total));
            if (done) break;
        }
    }

    /// <summary>Only posts newer than the newest known: pages from the top until one reaches known posts.</summary>
    private async Task IndexNew(SavedSearch search, Site site, string q, IndexState st, IndexJob job, CancellationToken ct)
    {
        var client = _sites[site];
        string? cursor = null;
        long newest = st.Newest;
        for (int pages = 0; pages < 200; pages++)
        {
            ct.ThrowIfCancellationRequested();
            job.Progress.Current = $"{Sites.Name(site)} · {q} · new posts";
            var page = await client.SearchAsync(q, cursor, ct).ConfigureAwait(false);
            var fresh = page.Posts.Where(p => p.Id > st.Newest).ToList();
            if (fresh.Count > 0)
            {
                job.Added += _db.AddToSearch(search.Id, fresh);
                newest = Math.Max(newest, fresh.Max(p => p.Id));
            }
            job.Progress.Step(page.Posts.Count);
            if (fresh.Count < page.Posts.Count || page.Next is null) break;
            cursor = page.Next;
        }
        _db.SaveState(st with { Newest = newest, LastCheck = DateTime.UtcNow });
    }

    /// <summary>
    /// Queues the saved tags that are due, in this order: never indexed or unfinished (first index); then those not checked for new
    /// posts for <paramref name="checkEvery"/>, oldest check first; then at most <paramref name="maxFull"/> full refreshes (scores and
    /// tags change), oldest first, so hundreds of saved tags don't all refresh in the same session.
    /// </summary>
    public void CheckAll(IEnumerable<SavedSearch> searches, TimeSpan fullEvery, TimeSpan? checkEvery = null, int maxFull = 25)
    {
        var states = _db.AllStates().GroupBy(s => s.Search).ToDictionary(g => g.Key, g => g.ToList());
        var now = DateTime.UtcNow;
        var first = new List<SavedSearch>();
        var check = new List<(SavedSearch s, DateTime last)>();
        var full = new List<(SavedSearch s, DateTime last, DateTime lastCheck)>();
        foreach (var s in searches.Where(x => !x.LiveOnly))
        {
            states.TryGetValue(s.Id, out var st);
            if (st is null || st.Count == 0 || st.Any(x => !x.Complete)) { first.Add(s); continue; }
            var lastFull = st.Min(x => x.LastFull ?? DateTime.MinValue);
            var lastCheck = st.Min(x => x.LastCheck ?? DateTime.MinValue);
            if (now - lastFull > fullEvery) full.Add((s, lastFull, lastCheck));
            else if (checkEvery is null || now - lastCheck > checkEvery) check.Add((s, lastCheck));
        }
        foreach (var s in first.OrderByDescending(x => x.Pinned)) Enqueue(s.Id);
        foreach (var (s, _) in check.OrderByDescending(x => x.s.Pinned).ThenBy(x => x.last)) Enqueue(s.Id);
        foreach (var (s, _, _) in full.OrderBy(x => x.last).Take(maxFull)) Enqueue(s.Id, full: true);
        // the rest: new posts only (when due), refreshed in a later session
        foreach (var (s, _, lc) in full.OrderBy(x => x.last).Skip(maxFull)) if (checkEvery is null || now - lc > checkEvery) Enqueue(s.Id);
    }
}
