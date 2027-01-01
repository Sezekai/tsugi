using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// The build's self-test (--selftest): fills a test database with made-up saved tags and posts (thumbnails placed in the cache,
/// so nothing is fetched), opens every screen, saves a picture of each, and fails if anything went wrong.
/// </summary>
public partial class MainWindow
{
    public async Task<int> RunSelfTest()
    {
        int code = 0;
        try
        {
            await Task.Delay(1500);
            Seed();
            RefreshSearches();
            OpenAll();
            await Task.Delay(2500);
            Shot("01-all-saved-tags");
            if (View.Items.Count < 20) { AppLog.Error($"Self-test: only {View.Items.Count} tiles in the blended view."); code = 2; }
            if (!View.Items.Any(e => e.Copies.Count > 1)) { AppLog.Error("Self-test: the same picture on two sites wasn't merged."); code = 2; }

            OpenSaved(_searches.First());
            await Task.Delay(1500); { var rr = SearchBox.GetRectFromCharacterIndex(0); if (Math.Abs(rr.X - SearchBox.Padding.Left) > 6) AppLog.Error($"Self-test: the search text starts at {rr.X:0} px, not after its {SearchBox.Padding.Left:0} px padding."); } Shot("02-one-saved-tag");
            LayGrid.IsChecked = true; await Task.Delay(800); Shot("03-grid");
            LayList.IsChecked = true; await Task.Delay(800); Shot("04-list");
            LayMasonry.IsChecked = true; await Task.Delay(500);

            _current!.Filters.Ratings.Add(Rating.General); _current.Filters.Kinds.Add(MediaKind.Image); UpdateChips();
            SetSort(new() { new SortLevel(SortKey.Score, true), new SortLevel(SortKey.Posted, true) });
            await Task.Delay(800); Shot("05-filtered-sorted");
            _current.Filters = new FilterSet(); UpdateChips(); SetSort(new() { new SortLevel(SortKey.Posted, true) });

            View.SelectedIndex = 0;
            _ticked.Add(View.Items[0].Key); _ticked.Add(View.Items[1].Key); UpdateTickBar();
            await Task.Delay(500); Shot("06-ticked");
            _ticked.Clear(); UpdateTickBar();

            ShowHoverCard(View.Items[0], View.RectOf(0));
            await Task.Delay(600);
            if (_hoverCard is { } card) Shot("07-hover-card", card);
            HideHover();

            // the right-click menu and the filter and sort pop-outs
            OnTileContext(0, new Point(20, 20)); await Task.Delay(500);
            if (Ui.LastMenu is { } menu) { Shot("19-right-click-menu", menu); menu.IsOpen = false; }
            OnFiltersButton(FiltersBtn, new RoutedEventArgs()); await Task.Delay(600);
            if (Ui.LastPop?.Child is FrameworkElement fp) Shot("20-filters", fp);
            if (Ui.LastPop is { } fpop) fpop.IsOpen = false;
            OnSortButton(SortBtn, new RoutedEventArgs()); await Task.Delay(600);
            if (Ui.LastPop?.Child is FrameworkElement sp) Shot("21-sort", sp);
            if (Ui.LastPop is { } spop) spop.IsOpen = false;

            // the viewer, with a parent and its children in the strip
            int gridOffsetIndex = 2;
            OpenViewer(gridOffsetIndex);
            await Task.Delay(3500);
            var first = View.Items[gridOffsetIndex].Best;
            var family = View.Items.Take(8).Select(x => x.Best).ToList();
            _vCts?.Cancel();          // the picture's own look-up (which finds no sets offline) mustn't replace the test's strip
            BuildStrip(first, new(), family, CancellationToken.None);
            await Task.Delay(800); Shot("08-viewer");
            if (_vStripHost?.Visibility != Visibility.Visible) AppLog.Error("Self-test: the parent/child strip didn't show.");
            if (VEntry is { } ve0)
            {
                string qText = (_vQueueBtn?.Content as System.Windows.Controls.StackPanel)?.Children.OfType<System.Windows.Controls.TextBlock>().LastOrDefault()?.Text ?? "";
                if (_marks.InQueue(ve0) != (qText == "In queue")) AppLog.Error($"Self-test: the viewer's queue button says \"{qText}\" for a picture that is{(_marks.InQueue(ve0) ? "" : "n't")} queued.");
            }
            ToggleViewerPanel(); await Task.Delay(500); Shot("09-viewer-no-panel"); ToggleViewerPanel();
            // into the set, then Back to the picture, then Back to the grid
            var before = _current;
            OpenPostsInViewer(family, family[3], "Parent and children (8)");
            await Task.Delay(3500); Shot("22-viewer-in-a-set");
            if (_vStripHost?.Visibility != Visibility.Visible) AppLog.Error("Self-test: the strip went away inside a set.");
            int was = _vIndex; StripStep(1); await Task.Delay(400);
            if (_vIndex != was + 1) AppLog.Error($"Self-test: Ctrl+→ didn't move along the set ({was} → {_vIndex}).");
            StripStep(-1); await Task.Delay(300);
            ToggleStrip(); await Task.Delay(300);
            if (_vStripHost?.Visibility == Visibility.Visible) AppLog.Error("Self-test: P didn't hide the strip.");
            ShowInViewer(_vIndex + 1); await Task.Delay(500);
            if (_vStripHost?.Visibility == Visibility.Visible) AppLog.Error("Self-test: the hidden strip came back on the next picture.");
            ToggleStrip(); await Task.Delay(300);
            if (_vStripHost?.Visibility != Visibility.Visible) AppLog.Error("Self-test: P didn't show the strip again.");
            if (_current?.Kind != "set" || !ViewerOpen) AppLog.Error("Self-test: opening a set from the strip didn't show it in the viewer.");
            GoBack(); await Task.Delay(800);
            if (_current != before || !ViewerOpen || _vIndex != gridOffsetIndex) AppLog.Error($"Self-test: Back from a set didn't return to the picture (view {_current?.Title}, viewer {ViewerOpen}, at {_vIndex}).");
            GoBack(); await Task.Delay(600);
            if (ViewerOpen) AppLog.Error("Self-test: Back from the viewer didn't return to the grid.");
            GoForward(); await Task.Delay(600);
            if (!ViewerOpen) AppLog.Error("Self-test: Forward didn't open the viewer again.");
            CloseViewer();

            // a second tab
            OpenSaved(_searches.Skip(1).First(), newTab: true); await Task.Delay(400);
            if (_tabs.Count != 2) AppLog.Error($"Self-test: a new tab didn't open ({_tabs.Count} tabs).");
            SwitchTab(_tabs[1]); await Task.Delay(1500); Shot("17-tabs");
            SwitchTab(_tabs[0]); await Task.Delay(600);

            // the queue picker (a dialog: pictured, then closed)
            var shotTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            shotTimer.Tick += (_, _) => { shotTimer.Stop(); var dw = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w != this); if (dw?.Content is FrameworkElement dc) Shot("23-queue-picker", dc); dw?.Close(); };
            shotTimer.Start();
            PickQueue(3, null);

            if (_categories.FirstOrDefault() is { } cat) { OpenCategory(cat); await Task.Delay(1500); Shot("10-category"); }

            ShowScreen("Queues"); await Task.Delay(1200); Shot("11-queues");
            AddImported(Importers.FirefoxHtml("<DL><p><DT><H3>Artists</H3><DL><p><DT><A HREF=\"https://danbooru.donmai.us/posts?tags=alpha_artist\">a</A><DT><A HREF=\"https://danbooru.donmai.us/posts?tags=alpha_artist+order%3Ascore\">b</A><DT><A HREF=\"https://www.zerochan.net/Beta+Artist\">c</A><DT><A HREF=\"https://konachan.com/post?tags=x\">d</A></DL><p></DL><p>"));
            ShowScreen("Import"); await Task.Delay(1200); Shot("12-import");
            ShowScreen("Settings"); await Task.Delay(2000); Shot("13-settings");
            ShowScreen("Look"); await Task.Delay(1500); Shot("14-look");
            ShowScreen("History"); await Task.Delay(1500); Shot("18-history");
            ShowScreen("Manage"); _mgTags.Add(_searches.First().Id); FillManage(); await Task.Delay(1200); Shot("24-manage");
            _mgTags.Clear();
            ShowScreen("Browse"); await Task.Delay(600);
            OnExpandCollections(this, new RoutedEventArgs()); await Task.Delay(1000);
            if (Application.Current.Windows.OfType<Window>().LastOrDefault(x => x.Title == "Collections") is { } cw) { Shot("25-collections-window", (FrameworkElement)cw.Content); cw.Close(); }
            else AppLog.Error("Self-test: the collections window didn't open.");
            OnExpandTags(this, new RoutedEventArgs()); await Task.Delay(1000);
            if (Application.Current.Windows.OfType<Window>().LastOrDefault(x => x.Title == "Saved tags") is { } tw) { Shot("26-saved-tags-window", (FrameworkElement)tw.Content); tw.Close(); }
            else AppLog.Error("Self-test: the saved tags window didn't open.");
            if (_categories.Count > 0)
            {
                OpenCategory(_categories[0]); await Task.Delay(1500);
                if (SideCatChip.Visibility != Visibility.Visible) AppLog.Error("Self-test: opening a collection didn't narrow the saved tags list.");
                Shot("27-sidebar-collection", Side);
                SetSideCat(0);
            }
            ShowScreen("Browse");
            ToggleKeys(); await Task.Delay(600); Shot("15-keys"); ToggleKeys();
            // every built-in theme, on a saved tag
            OpenSaved(_searches.First()); LayMasonry.IsChecked = true; await Task.Delay(1500);
            foreach (var pre in Looks.Presets.Skip(1)) { Looks.Apply(Looks.FromPreset(pre)); await Task.Delay(700); Shot("theme-" + pre.Id); }
            Looks.Apply(Looks.FromPreset(Looks.Presets[0]));
            // the smallest window
            WindowState = WindowState.Normal; Width = MinWidth; Height = MinHeight;
            await Task.Delay(1200); Shot("16-small-window");
            WindowState = WindowState.Maximized; await Task.Delay(800);
            await RunPerf();

            // recording a slow spell names the code the window's thread was in
            var rec = Watchdog.Record(TimeSpan.FromSeconds(4), "the self-test");
            await Task.Delay(700);
            await Dispatcher.InvokeAsync(() => SelfTestBusyWork(2500));
            var res = await rec;
            if (res is null) AppLog.Error("Self-test: recording the window's thread failed (see the line above).");
            else
            {
                if (App.ShotsDir is { } pdir) { Directory.CreateDirectory(pdir); File.WriteAllText(Path.Combine(pdir, "profile.txt"), res.Summary + "\n\n" + res.Report); }
                if (!res.Report.Contains("SelfTestBusyWork")) AppLog.Error("Self-test: the recording didn't name the busy method: " + res.Summary);
            }
        }
        catch (Exception e)
        {
            AppLog.Crash(e, "the self-test");
            AppLog.Error("Self-test failed: " + e);
            code = 1;
        }
        if (AppLog.All.Any(l => l.Level == AppLog.Level.Error) && code == 0) code = 3;
        AppLog.Info($"Self-test finished with code {code}.");
        return code;
    }

    /// <summary>Keeps the window's thread busy (for the recording check).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void SelfTestBusyWork(int ms)
    {
        var sw = Stopwatch.StartNew(); double x = 0;
        while (sw.ElapsedMilliseconds < ms) for (int i = 0; i < 2000; i++) x += Math.Sqrt(i + x % 7) * 1e-12;
        if (x < 0) AppLog.Info("");
    }

    /// <summary>Made-up saved tags, posts on several sites (some the same picture), a category and a queue.</summary>
    private void Seed()
    {
        var png = Path.Combine(AppContext.BaseDirectory, "selftest.png");
        if (!File.Exists(png))
        {
            // draw a small picture to stand in for every thumbnail
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0xff, 0x8f, 0xb0), Color.FromRgb(0xb3, 0x8c, 0xff), 45), null, new Rect(0, 0, 360, 480));
                dc.DrawEllipse(Brushes.White, null, new Point(180, 200), 70, 70);
            }
            var rtb = new RenderTargetBitmap(360, 480, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new JpegBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(png); enc.Save(fs);
        }
        var cat = new Category { Name = "Artists", Colour = Looks.Category[0] };
        _db.SaveCategory(cat);
        var rnd = new Random(7);
        var now = DateTime.UtcNow;
        var queuePosts = new List<Post>();
        for (int t = 0; t < 4; t++)
        {
            var s = new SavedSearch { Name = $"test artist {t + 1}" };
            foreach (var site in Sites.All) s.Queries[site] = new() { TagText.ForSite($"test_artist_{t + 1}", site) };
            if (t == 1) s.Off.Add(Site.Zerochan);
            if (t < 2) s.Categories.Add(cat.Id);
            long id = _db.SaveSearch(s);
            var posts = new List<Post>();
            for (int i = 0; i < 12; i++)
            {
                var site = Sites.All[(i + t) % 4];
                string md5 = (t * 100 + i).ToString("x32");
                var p = new Post
                {
                    Site = site, Id = 1000 + t * 100 + i, Md5 = md5, Width = 800 + rnd.Next(1200), Height = 800 + rnd.Next(1600), FileSize = site == Site.Gelbooru ? 0 : 200_000 + rnd.Next(5_000_000),
                    Ext = i % 7 == 6 ? "mp4" : "jpg", FileUrl = "https://example.invalid/file.jpg", PreviewUrl = "https://example.invalid/preview.jpg", CreatedUtc = now.AddDays(-rnd.Next(400)),
                    DateIsEstimate = site == Site.Zerochan, Score = site == Site.Zerochan ? null : rnd.Next(site == Site.Danbooru ? 600 : 60), FavCount = site == Site.Danbooru ? rnd.Next(500) : null,
                    Rating = site == Site.Zerochan ? Rating.Unknown : (Rating)rnd.Next(4), Tags = new[] { $"test_artist_{t + 1}", "1girl", "solo", "long_hair", "smile" },
                    Artists = new[] { $"test_artist_{t + 1}" }, Characters = new[] { "test_character" }, Copyrights = new[] { "test_series" },
                };
                p.SampleUrl = p.FileUrl;
                posts.Add(p);
                // the same picture on a second site
                if (i % 5 == 0) posts.Add(new Post { Site = site == Site.Danbooru ? Site.Gelbooru : Site.Danbooru, Id = 9000 + t * 100 + i, Md5 = md5, Width = p.Width, Height = p.Height, Ext = "jpg", FileUrl = p.FileUrl, PreviewUrl = p.PreviewUrl, CreatedUtc = p.CreatedUtc.AddHours(2), Score = 5, Rating = p.Rating, Tags = p.Tags, Artists = p.Artists });
            }
            foreach (var p in posts)
            {
                var thumb = _previews.PathFor(p);
                Directory.CreateDirectory(Path.GetDirectoryName(thumb)!);
                File.Copy(png, thumb, true);
                var full = Path.Combine(ViewerCacheDir, $"{(int)p.Site}-{p.Id}-o.{Post.ExtOf(p.DownloadUrl, "jpg")}");
                Directory.CreateDirectory(ViewerCacheDir);
                if (p.Kind == MediaKind.Image) File.Copy(png, full, true);
            }
            _db.AddToSearch(id, posts);
            _db.SaveState(new IndexState(id, Site.Danbooru, s.Queries[Site.Danbooru][0], posts.Max(p => p.Id), null, true, DateTime.UtcNow, DateTime.UtcNow, posts.Count));
            queuePosts.AddRange(posts.Take(3));
        }
        long q = _db.AddQueue("Test queue", Path.Combine(Path.GetTempPath(), "tsugi-selftest-downloads"));
        _db.AddToQueue(q, queuePosts);
        _db.SetItem(q, queuePosts[0].Key, ItemState.Done, "", Path.Combine(Path.GetTempPath(), "x.jpg"));
        _db.SetItem(q, queuePosts[1].Key, ItemState.Skipped, @"You already have it: E:\Pictures\IMGs\x.jpg");
        _db.SetItem(q, queuePosts[2].Key, ItemState.Failed, "Danbooru answered 404 for the file.");
        _marks.Refresh();
    }

    private void Shot(string name, FrameworkElement? what = null)
    {
        try
        {
            if (App.ShotsDir is not { } dir) return;
            var w = what ?? (FrameworkElement)this;
            Directory.CreateDirectory(dir);
            w.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(w);
            var rtb = new RenderTargetBitmap(Math.Max(1, (int)(w.ActualWidth * dpi.DpiScaleX)), Math.Max(1, (int)(w.ActualHeight * dpi.DpiScaleY)), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(Path.Combine(dir, name + ".png"));
            enc.Save(fs);
        }
        catch (Exception e) { AppLog.Warn($"Couldn't save the picture {name}: {e.Message}"); }
    }
}
