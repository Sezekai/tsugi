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
            await Task.Delay(1500); { var rr = SearchBox.GetRectFromCharacterIndex(0); Toast($"diag: text x={rr.X:0} box w={SearchBox.ActualWidth:0} pad={SearchBox.Padding.Left} align={SearchBox.TextAlignment}/{SearchBox.HorizontalContentAlignment} flow={SearchBox.FlowDirection}"); } await Task.Delay(300); Shot("02-one-saved-tag");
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
            if (_hoverPop?.Child is FrameworkElement card) Shot("07-hover-card", card);
            HideHover();

            OpenViewer(0);
            await Task.Delay(2500); Shot("08-viewer");
            ToggleViewerPanel(); await Task.Delay(500); Shot("09-viewer-no-panel"); ToggleViewerPanel();
            CloseViewer();

            if (_categories.FirstOrDefault() is { } cat) { OpenCategory(cat); await Task.Delay(1500); Shot("10-category"); }

            ShowScreen("Queues"); await Task.Delay(1200); Shot("11-queues");
            AddImported(Importers.FirefoxHtml("<DL><p><DT><H3>Artists</H3><DL><p><DT><A HREF=\"https://danbooru.donmai.us/posts?tags=alpha_artist\">a</A><DT><A HREF=\"https://danbooru.donmai.us/posts?tags=alpha_artist+order%3Ascore\">b</A><DT><A HREF=\"https://www.zerochan.net/Beta+Artist\">c</A><DT><A HREF=\"https://konachan.com/post?tags=x\">d</A></DL><p></DL><p>"));
            ShowScreen("Import"); await Task.Delay(1200); Shot("12-import");
            ShowScreen("Settings"); await Task.Delay(2000); Shot("13-settings");
            ShowScreen("Look"); await Task.Delay(1500); Shot("14-look");
            ShowScreen("Browse");
            ToggleKeys(); await Task.Delay(600); Shot("15-keys"); ToggleKeys();
            // every built-in theme, on a saved tag
            OpenSaved(_searches.First()); LayMasonry.IsChecked = true; await Task.Delay(1500);
            foreach (var pre in Looks.Presets.Skip(1)) { Looks.Apply(Looks.FromPreset(pre)); await Task.Delay(700); Shot("theme-" + pre.Id); }
            Looks.Apply(Looks.FromPreset(Looks.Presets[0]));
            // the smallest window
            WindowState = WindowState.Normal; Width = MinWidth; Height = MinHeight;
            await Task.Delay(1200); Shot("16-small-window");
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
