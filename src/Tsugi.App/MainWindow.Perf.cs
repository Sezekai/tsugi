using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// The self-test's timing pass: a library the size of a real one (hundreds of saved tags, thousands of posts, many queues and
/// collections), then the everyday actions timed from the click until the window has drawn the result. Written to perf.txt
/// beside the self-test pictures, and to the log (slow ones are marked).
/// </summary>
public partial class MainWindow
{
    private readonly StringBuilder _perf = new();
    private readonly List<(string what, double ms, double limit)> _perfRows = new();

    private async Task<double> Timed(string what, Action act, double limit)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var sw = Stopwatch.StartNew();
        act();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        double ms = sw.Elapsed.TotalMilliseconds;
        _perfRows.Add((what, ms, limit));
        return ms;
    }

    private void SeedBig()
    {
        var rnd = new Random(11);
        var now = DateTime.UtcNow;
        var png = Path.Combine(AppContext.BaseDirectory, "selftest.png");
        var cats = new List<Category>();
        for (int c = 0; c < 40; c++) { var cat = new Category { Name = $"Collection {c + 1}", Colour = Looks.Category[c % Looks.Category.Length] }; _db.SaveCategory(cat); cats.Add(cat); }
        var allPosts = new List<Post>();
        for (int t = 0; t < 400; t++)
        {
            var s = new SavedSearch { Name = $"big artist {t + 1:000}" };
            foreach (var site in Sites.All) s.Queries[site] = new() { TagText.ForSite($"big_artist_{t + 1}", site) };
            s.Categories.Add(cats[t % cats.Count].Id); if (t % 3 == 0) s.Categories.Add(cats[(t + 7) % cats.Count].Id);
            long id = _db.SaveSearch(s);
            var posts = new List<Post>();
            for (int i = 0; i < 40; i++)
            {
                var site = Sites.All[(i + t) % 4];
                var p = new Post
                {
                    Site = site, Id = 100000 + t * 1000 + i, Md5 = (500000 + t * 1000 + i).ToString("x32"), Width = 800 + rnd.Next(1200), Height = 800 + rnd.Next(1600), FileSize = 300_000 + rnd.Next(4_000_000),
                    Ext = "jpg", FileUrl = "https://example.invalid/file.jpg", PreviewUrl = "https://example.invalid/p.jpg", CreatedUtc = now.AddDays(-rnd.Next(900)), Score = rnd.Next(300),
                    Rating = (Rating)rnd.Next(4), Tags = new[] { $"big_artist_{t + 1}", "1girl", "solo", "long_hair", "smile", "looking_at_viewer", "blush", "dress", "flower", "outdoors" },
                    Artists = new[] { $"big_artist_{t + 1}" }, Characters = new[] { "test_character" }, Copyrights = new[] { "test_series" },
                };
                p.SampleUrl = p.FileUrl;
                posts.Add(p);
            }
            foreach (var p in posts.Take(8))
            {
                var thumb = _previews.PathFor(p);
                Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
                if (!File.Exists(thumb)) File.Copy(png, thumb, true);
            }
            _db.AddToSearch(id, posts);
            allPosts.AddRange(posts);
        }
        for (int q = 0; q < 25; q++)
        {
            long qid = _db.AddQueue($"Big queue {q + 1}", Path.Combine(Path.GetTempPath(), "tsugi-big-" + q));
            _db.AddToQueue(qid, allPosts.Skip(q * 300).Take(300).ToList());
        }
        for (int h = 0; h < 2000; h++)
            _db.AddHistory(new HistoryEntry { Kind = (HistoryKind)(h % 7), Title = $"history {h}", Key = "k" + h, Post = h % 7 == 2 ? allPosts[h] : null });
        _marks.Refresh();
    }

    private async Task RunPerf()
    {
        var sw = Stopwatch.StartNew();
        SeedBig();
        _perf.AppendLine($"Seeding the big library: {sw.ElapsedMilliseconds} ms");
        await Timed("Saved tags list refresh", RefreshSearches, 400);
        await Timed("Open All saved tags (16,000 posts)", () => OpenAll(), 1500);
        await Task.Delay(3000);
        await Timed("Open one saved tag", () => OpenSaved(_searches.First(s => s.Name.StartsWith("big"))), 250);
        await Task.Delay(800);
        await Timed("Open a collection", () => OpenCategory(_categories[3]), 600);
        await Task.Delay(1500);
        int lays = View.RelayoutCount;
        for (int k = 0; k < 3; k++) await Timed("Scroll the grid one step", () => { View.Offset += 400; }, 60);
        await Task.Delay(1000);
        // scrolling (and the header hiding as you do) must not lay the tiles out again
        if (View.RelayoutCount != lays) AppLog.Error($"Self-test: scrolling laid the tiles out again {View.RelayoutCount - lays} times.");
        // Back from a set opened far down a long view returns to the same picture (not one nearer the top)
        {
            int far = Math.Min(View.Items.Count - 10, 3000);
            OpenViewer(far); await Task.Delay(1200);
            _vCts?.Cancel();
            var fam = View.Items.Skip(far).Take(5).Select(x => x.Best).ToList();
            BuildStrip(fam[0], new(), fam, CancellationToken.None); await Task.Delay(300);
            StripStep(1); await Task.Delay(1500);
            GoBack(); await Task.Delay(2500);
            if (!ViewerOpen || _vIndex != far) AppLog.Error($"Self-test: Back from a set far down the view went to picture {_vIndex} instead of {far}.");
            CloseViewer(); await Task.Delay(500);
        }
        await Timed("Hover card", () => ShowHoverCard(View.Items[1], View.RectOf(1)), 80);
        await Timed("Hide hover card", HideHover, 40);
        await Timed("Right-click menu", () => OnTileContext(0, new Point(20, 20)), 120);
        if (Ui.LastMenu is { } m) m.IsOpen = false;
        await Timed("Filters pop-out", () => OnFiltersButton(FiltersBtn, new RoutedEventArgs()), 150);
        if (Ui.LastPop is { } fp) fp.IsOpen = false;
        await Timed("Sort pop-out", () => OnSortButton(SortBtn, new RoutedEventArgs()), 100);
        if (Ui.LastPop is { } sp) sp.IsOpen = false;
        await Timed("Find a saved tag (typing)", () => SideSearch.Text = "big artist 1", 150);
        await Timed("Clear the find box", () => SideSearch.Text = "", 150);
        await Timed("Open the viewer", () => OpenViewer(2), 250);
        for (int k = 0; k < 3; k++) await Timed("Next picture", () => ShowInViewer(_vIndex + 1), 120);
        await Timed("Close the viewer", CloseViewer, 120);
        await Timed("New tab", () => OpenSaved(_searches.Last(), newTab: true), 150);
        await Timed("Switch tab", () => SwitchTab(_tabs[^1]), 250);
        await Timed("Switch back", () => SwitchTab(_tabs[0]), 250);
        await Timed("Back", GoBack, 250);
        await Timed("Forward", GoForward, 250);
        // the log drawer open on a long log: new lines mustn't lay the whole log out again (a text box holding it all took
        // about a second per line late in a long session, and the slow-moment lines then kept it going)
        ShowLog();
        string filler = string.Concat(Enumerable.Repeat("Slow: System.Windows.Media.MediaContext.RenderMessageHandler · screen Browse, view search \"x\", 10 tiles, viewer open · ", 3));
        for (int i = 0; i < 3000; i++) _logLines.Add(new AppLog.Line(DateTime.Now, i % 5 == 0 ? AppLog.Level.Warn : AppLog.Level.Info, $"{i:N0}  {filler}"));
        LogToEnd(); await Task.Delay(800);
        await Timed("Log open with 3,000 long lines: 50 more arrive", () => { for (int i = 0; i < 50; i++) QueueLogLine(new AppLog.Line(DateTime.Now, AppLog.Level.Warn, "new " + filler)); FlushLog(); }, 120);
        await Timed("Log open: jump to the top", () => LogList.ScrollIntoView(_logLines[0]), 150);
        await Timed("Log open: jump to the end", LogToEnd, 150);
        Shot("28-log");
        await Timed("Close the log", HideLog, 120);
        foreach (var screen in new[] { "Queues", "History", "Manage", "Settings", "Look", "Import", "Browse" })
        {
            await Timed("Screen: " + screen, () => ShowScreen(screen), 300);
            await Task.Delay(400);
        }
        _perf.AppendLine();
        int over = 0;
        foreach (var (what, ms, limit) in _perfRows)
        {
            bool bad = ms > limit; if (bad) over++;
            _perf.AppendLine($"{(bad ? "SLOW" : "ok  ")}  {ms,8:0.0} ms  (limit {limit:0})  {what}");
        }
        _perf.Insert(0, $"Tsugi timing pass: {over} of {_perfRows.Count} over their limit (CI runs without a graphics card, so drawing is slower than on a PC).\n");
        _perf.AppendLine().AppendLine("Window work over " + Watchdog.LimitMs + " ms during the whole self-test:").AppendLine(Watchdog.Summary());
        AppLog.Info(_perf.ToString());
        if (App.ShotsDir is { } dir) { Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "perf.txt"), _perf.ToString()); }
    }
}
