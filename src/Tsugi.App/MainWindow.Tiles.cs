using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;
using Tsugi.Data.Boorus;

namespace Tsugi.App;

/// <summary>Tiles: choosing and ticking, the right-click menu, the hover card, the tick bar, queues and single downloads.</summary>
public partial class MainWindow
{
    // ---- choosing and ticking ----

    private void OnTileClick(int i, ModifierKeys mods)
    {
        if (i < 0 || i >= View.Items.Count) return;
        var e = View.Items[i];
        if (mods.HasFlag(ModifierKeys.Shift) && _tickAnchor >= 0)
        {
            int a = Math.Min(_tickAnchor, i), b = Math.Max(_tickAnchor, i);
            for (int k = a; k <= b; k++) _ticked.Add(View.Items[k].Key);
        }
        else if (mods.HasFlag(ModifierKeys.Control))
        {
            if (!_ticked.Add(e.Key)) _ticked.Remove(e.Key);
            _tickAnchor = i;
        }
        else
        {
            if (View.SelectedIndex == i && _ticked.Count == 0) { OpenViewer(i); return; }
            View.SelectedIndex = i;
            _tickAnchor = i;
        }
        UpdateTickBar();
        View.InvalidateVisual();
    }

    private List<Entry> TickedOrSelected()
    {
        if (_ticked.Count > 0) return View.Items.Where(e => _ticked.Contains(e.Key)).ToList();
        return View.SelectedIndex >= 0 && View.SelectedIndex < View.Items.Count ? new() { View.Items[View.SelectedIndex] } : new();
    }

    private Border? _tickBar;
    private TextBlock? _tickText;

    private void UpdateTickBar()
    {
        View.AnyTicked = _ticked.Count > 0;
        if (_tickBar is null)
        {
            _tickText = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            var row = new WrapPanel();
            row.Children.Add(_tickText);
            void Add(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(0, 0, 6, 0); row.Children.Add(b); }
            Add("Add to queue…", () => AddToQueue(TickedOrSelected().Select(x => x.Best).ToList()), "Primary", "Add the ticked pictures to a download queue (Q)");
            Add("Download", () => DownloadNow(TickedOrSelected()), null, "Download the ticked pictures now, into a folder you choose");
            Add("Favourite", () => _ = Favourite(TickedOrSelected()), null, "Favourite on your accounts (V)");
            Add("Tick this page", TickPage, "Ghost", "Tick everything on screen");
            Add("Tick all", () => { foreach (var x in View.Items) _ticked.Add(x.Key); UpdateTickBar(); View.InvalidateVisual(); }, "Ghost", "Tick everything shown (Ctrl+A)");
            Add("Clear", () => { _ticked.Clear(); UpdateTickBar(); View.InvalidateVisual(); }, "Ghost", "Untick everything (Esc)");
            _tickBar = new Border { Child = row, Background = Ui.R("BannerFill"), BorderBrush = Ui.R("BannerLine"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(14, 8, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            Work.Children.Add(_tickBar);
        }
        _tickBar.Visibility = _ticked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _tickText!.Text = $"{_ticked.Count:N0} ticked";
    }

    private void TickPage()
    {
        for (int i = 0; i < View.Items.Count; i++)
        {
            var r = View.RectOf(i);
            if (r.Bottom > 0 && r.Top < View.ActualHeight) _ticked.Add(View.Items[i].Key);
        }
        UpdateTickBar(); View.InvalidateVisual();
    }

    private void OnTileContext(int i, Point at)
    {
        if (i < 0 || i >= View.Items.Count) return;
        var e = View.Items[i];
        if (!_ticked.Contains(e.Key)) View.SelectedIndex = i;
        var many = _ticked.Contains(e.Key) && _ticked.Count > 1 ? TickedOrSelected() : new List<Entry> { e };
        var menu = new ContextMenu();
        void Add(string label, Action a) { var mi = new MenuItem { Header = label }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        if (many.Count == 1)
        {
            Add("Open", () => OpenViewer(i));
            Add("Download (Save As…)", () => _ = SaveAs(e.Best));
        }
        Add(many.Count == 1 ? "Add to queue…" : $"Add {many.Count} to queue…", () => AddToQueue(many.Select(x => x.Best).ToList()));
        Add(many.Count == 1 ? "Favourite" : $"Favourite {many.Count}", () => _ = Favourite(many));
        if (many.Count == 1)
        {
            menu.Items.Add(new Separator());
            foreach (var c in e.Copies) { var cc = c; Add($"Open on {Sites.Name(c.Site)}", () => OpenPath(cc.PageUrl)); }
            Add("Copy link", () => { try { Clipboard.SetText(e.Best.PageUrl); Toast("Link copied."); } catch { } });
            if (_marks.Owned(e.Best) is { } own) Add("Show the file you have", () => ShowInExplorer(own));
            else if (_marks.Downloaded(e.Best) is { } dl) Add("Show the downloaded file", () => ShowInExplorer(dl));
        }
        menu.Items.Add(new Separator());
        Add(_ticked.Contains(e.Key) ? "Untick" : "Tick", () => { if (!_ticked.Add(e.Key)) _ticked.Remove(e.Key); UpdateTickBar(); View.InvalidateVisual(); });
        menu.IsOpen = true;
    }

    private static void ShowInExplorer(string path) { try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } }

    // ---- the hover card (like Danbooru's) ----

    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Popup? _hoverPop;
    private int _hoverIndex = -1;

    private void OnHover(int i)
    {
        _hoverTimer.Stop();
        HideHover();
        _hoverIndex = i;
        if (i < 0 || ViewerOpen || _settings.HoverDelayMs <= 0) return;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(150, _settings.HoverDelayMs));
        _hoverTimer.Tick -= HoverTick; _hoverTimer.Tick += HoverTick;
        _hoverTimer.Start();
    }

    private void HoverTick(object? s, EventArgs e)
    {
        _hoverTimer.Stop();
        int i = _hoverIndex;
        if (i < 0 || i >= View.Items.Count || View.HoverIndex != i || !IsActive) return;
        ShowHoverCard(View.Items[i], View.RectOf(i));
    }

    private void HideHover() { if (_hoverPop is not null) _hoverPop.IsOpen = false; }

    private void ShowHoverCard(Entry e, Rect tile)
    {
        var b = e.Best;
        var stack = new StackPanel();
        // a bigger look at it
        var img = new Image { Stretch = Stretch.Uniform, MaxHeight = 300, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        img.Source = _thumbs.Get(b);
        stack.Children.Add(img);
        var head = new WrapPanel();
        foreach (var c in e.Copies)
        {
            var badge = new Border { Background = Ui.Brush(Sites.Colour(c.Site)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 0, 6, 4) };
            badge.Child = new TextBlock { Text = $"{Sites.Badge(c.Site)} {c.Id}", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
            head.Children.Add(badge);
        }
        stack.Children.Add(head);
        string Facts(Post p) => string.Join("  ·  ", new[]
        {
            p.Width > 0 ? $"{p.Width}×{p.Height}" : null,
            p.FileSize > 0 ? Human.Size(p.FileSize) : null,
            p.DownloadExt.Length > 0 ? p.DownloadExt.ToUpperInvariant() : null,
            p.Rating != Rating.Unknown ? Sites.RatingName(p.Rating) : null,
            p.Score is int sc ? $"score {sc:N0}" : null,
            p.FavCount is int fc ? $"{fc:N0} favs" : null,
            (p.DateIsEstimate ? "≈ " : "") + p.CreatedUtc.ToLocalTime().ToString("d MMM yyyy"),
        }.Where(x => x is not null));
        foreach (var c in e.Copies) stack.Children.Add(new TextBlock { Text = (e.Copies.Count > 1 ? Sites.Name(c.Site) + ": " : "") + Facts(c), Foreground = Ui.R("Sec"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
        void Group(string title, IEnumerable<string> tags, TagKind kind)
        {
            var l = tags.Distinct().ToList();
            if (l.Count == 0) return;
            stack.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Faint"), Margin = new Thickness(0, 8, 0, 2) });
            var wrap = new WrapPanel();
            foreach (var t in l.Take(kind == TagKind.General ? 40 : 12)) wrap.Children.Add(new TextBlock { Text = t.Replace('_', ' '), Foreground = KindBrush(kind), FontSize = 12, Margin = new Thickness(0, 0, 10, 2) });
            if (l.Count > (kind == TagKind.General ? 40 : 12)) wrap.Children.Add(new TextBlock { Text = $"+{l.Count - 40} more", Foreground = Ui.R("Faint"), FontSize = 12 });
            stack.Children.Add(wrap);
        }
        var all = e.Copies;
        Group("Artist", all.SelectMany(c => c.Artists), TagKind.Artist);
        Group("Copyright", all.SelectMany(c => c.Copyrights), TagKind.Copyright);
        Group("Character", all.SelectMany(c => c.Characters), TagKind.Character);
        var grouped = all.SelectMany(c => c.Artists.Concat(c.Copyrights).Concat(c.Characters).Concat(c.Meta)).ToHashSet();
        Group("General", b.Tags.Where(t => !grouped.Contains(t)), TagKind.General);
        Group("Meta", all.SelectMany(c => c.Meta), TagKind.Meta);
        if (_marks.Owned(b) is { } own) stack.Children.Add(new TextBlock { Text = "You have it: " + own, Foreground = Ui.R("Ok"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });

        _hoverPop ??= new Popup { AllowsTransparency = true, Placement = PlacementMode.Relative, PlacementTarget = View, StaysOpen = true, IsHitTestVisible = false };
        var card = new Border { Child = stack, Width = 400, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(8), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 } };
        TextElement.SetForeground(card, Ui.R("Text"));
        TextElement.SetFontFamily(card, (FontFamily)FindResource("AppFont"));
        _hoverPop.Child = card;
        // beside the tile: to the right when there's room, else to the left
        double x = tile.Right + 4 + 420 < View.ActualWidth ? tile.Right + 4 : Math.Max(0, tile.Left - 420);
        _hoverPop.HorizontalOffset = x;
        _hoverPop.VerticalOffset = Math.Max(0, Math.Min(tile.Top, View.ActualHeight - 520));
        _hoverPop.IsOpen = true;
        // Gelbooru lists no tag types: fetch them, then refresh the card
        if (b.Site == Site.Gelbooru && b.Artists.Length == 0 && b.Characters.Length == 0)
            _ = Task.Run(async () =>
            {
                try { await _sites[Site.Gelbooru].DetailsAsync(b, CancellationToken.None); } catch { return; }
                Dispatcher.BeginInvoke(() => { if (_hoverPop?.IsOpen == true && View.HoverIndex >= 0 && View.HoverIndex < View.Items.Count && View.Items[View.HoverIndex] == e) ShowHoverCard(e, tile); });
            });
    }

    // ---- queues ----

    /// <summary>Asks which queue (or a new one), then adds the posts. Posts already in that queue are skipped and counted.</summary>
    private void AddToQueue(List<Post> posts, string? suggestedName = null)
    {
        if (posts.Count == 0) { Toast("Choose or tick pictures first."); return; }
        long? q = PickQueue(posts.Count, suggestedName);
        if (q is not long id) return;
        int added = _db.AddToQueue(id, posts);
        _marks.RefreshQueued();
        View.InvalidateVisual();
        string name = _db.Queues().FirstOrDefault(x => x.Id == id)?.Name ?? "";
        Toast($"{added:N0} added to \"{name}\"" + (added < posts.Count ? $", {posts.Count - added:N0} already there" : "") + ".");
        RefreshQueuesSoon();
    }

    /// <summary>The queue picker: pinned queues first, then the rest newest first, with counts and a search; or a new queue.</summary>
    private long? PickQueue(int count, string? suggestedName)
    {
        long? pick = null;
        var panel = new StackPanel { Width = 460 };
        panel.Children.Add(Ui.Note($"{Human.Count(count, "picture", "pictures")} to add."));
        var newRow = new DockPanel { Margin = new Thickness(0, 6, 0, 10) };
        var newName = new TextBox { Text = suggestedName ?? _current?.Title ?? "" };
        var make = Ui.Btn("New queue", () => { }, "Primary");
        make.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(make, Dock.Right); newRow.Children.Add(make); newRow.Children.Add(newName);
        panel.Children.Add(Ui.Head("A new queue"));
        panel.Children.Add(newRow);
        panel.Children.Add(Ui.Head("Or one you have"));
        var find = new TextBox { ToolTip = "Find a queue" };
        panel.Children.Add(find);
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(list);
        var queues = _db.Queues();
        void Fill()
        {
            list.Children.Clear();
            string f = find.Text.Trim();
            foreach (var q in queues.Where(q => f.Length == 0 || q.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            {
                var row = new DockPanel();
                var pin = new TextBlock { Text = q.Pinned ? "\uE718" : "", FontFamily = Ui.Icons, FontSize = 12, Width = 18, Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(pin, Dock.Left); row.Children.Add(pin);
                var c = new TextBlock { Text = Human.Count(q.Count, "item", "items"), Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                DockPanel.SetDock(c, Dock.Right); row.Children.Add(c);
                row.Children.Add(new TextBlock { Text = q.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var b = new Button { Content = row, Style = Ui.S("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 4, 6, 4) };
                long id = q.Id;
                b.Click += (_, _) => { pick = id; Dialog.CloseFor(b); };
                list.Children.Add(b);
            }
            if (queues.Count == 0) list.Children.Add(Ui.Note("No queues yet: name a new one above."));
        }
        find.TextChanged += (_, _) => Fill();
        Fill();
        make.Click += (_, _) =>
        {
            string n = newName.Text.Trim();
            if (n.Length == 0) { newName.Focus(); return; }
            var existing = queues.FirstOrDefault(q => q.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            pick = existing?.Id ?? _db.AddQueue(n, Path.Combine(_settings.DownloadsDir, FileNames.Safe(n)));
            Dialog.CloseFor(make);
        };
        newName.KeyDown += (_, e) => { if (e.Key == Key.Enter) { make.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; } };
        Dialog.Custom(this, "Add to a queue", panel, "Close", null);
        return pick;
    }

    /// <summary>Every result of the current view, including what hasn't loaded yet (live searches load the rest first).</summary>
    private async Task AddAllResults()
    {
        var v = _current;
        if (v is null) return;
        if (v.Feed is { AllDone: false } feed)
        {
            var job = new JobProgress("Loading every result", feed.Status.Sum(s => s.Total ?? 0));
            _opJob = job;
            try { await feed.LoadAllAsync(n => { job.SetDone(n); job.Current = $"{n:N0} loaded"; }, v.Cts.Token); }
            catch (OperationCanceledException) { return; }
            finally { job.Finish(); }
            Reload(true);
        }
        var posts = (_shown?.Entries ?? new()).Select(e => e.Best).ToList();
        if (posts.Count == 0) return;
        if (posts.Count > 200 && !Dialog.Ask(this, $"Add all {posts.Count:N0} results to a queue?", "Every picture in this view (with its filters) goes into the queue you choose next.", $"Choose a queue for {posts.Count:N0}", false)) return;
        AddToQueue(posts, v.Title);
    }

    private void OnQueueAll(object s, RoutedEventArgs e) => _ = AddAllResults();

    // ---- single downloads ----

    /// <summary>Download one original with the Save As dialog, named as the site's own Save As names it.</summary>
    private async Task SaveAs(Post p)
    {
        try { if (p.FileUrl.Length == 0 || (p.Site == Site.Zerochan && p.FileSize == 0)) p = await _sites[p.Site].DetailsAsync(p, CancellationToken.None); }
        catch (Exception e) { Toast("Couldn't read the post: " + e.Message, true); return; }
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = FileNames.WebName(p), Title = "Save the original", Filter = $"{p.DownloadExt.ToUpperInvariant()} file|*.{p.DownloadExt}|All files|*.*", OverwritePrompt = true };
        if (Directory.Exists(_settings.LastSaveFolder)) dlg.InitialDirectory = _settings.LastSaveFolder;
        if (dlg.ShowDialog(this) != true) return;
        string path = dlg.FileName;
        _settings.LastSaveFolder = Path.GetDirectoryName(path) ?? ""; _settings.Save();
        // Save As asked about replacing; Tsugi still never overwrites without that answer
        if (File.Exists(path)) { try { File.Delete(path); } catch (Exception e) { Toast("That file can't be replaced: " + e.Message, true); return; } }
        var af = new ActiveFile { Name = Path.GetFileName(path) };
        var job = new JobProgress("Downloading " + af.Name, 0) { Current = af.Name };
        _opJob = job; _opFile = af;
        try
        {
            await _downloader.DownloadFileAsync(p, path, af, CancellationToken.None);
            _db.AddDownload(p, path);
            _marks.Remember(p, path);
            job.Finish();
            _lastResult = $"Saved {Path.GetFileName(path)} ({Human.Size(new FileInfo(path).Length)})";
            Toast(_lastResult);
            View.InvalidateVisual();
        }
        catch (Exception e) { job.Finish(); Toast("The download failed: " + e.Message, true); AppLog.Error($"Saving {p.PageUrl} failed: {e.Message}"); }
        finally { _opFile = null; }
    }

    /// <summary>Downloads the chosen pictures now into a folder you pick (through a one-off queue, so progress and skips show).</summary>
    private void DownloadNow(List<Entry> entries)
    {
        if (entries.Count == 0) return;
        if (entries.Count == 1) { _ = SaveAs(entries[0].Best); return; }
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Where should the {entries.Count} pictures go?" };
        if (Directory.Exists(_settings.LastSaveFolder)) dlg.InitialDirectory = _settings.LastSaveFolder;
        if (dlg.ShowDialog(this) != true) return;
        _settings.LastSaveFolder = dlg.FolderName; _settings.Save();
        long id = _db.AddQueue($"{_current?.Title ?? "Download"} ({DateTime.Now:d MMM HH:mm})", dlg.FolderName);
        _db.AddToQueue(id, entries.Select(e => e.Best));
        _downloader.Start(new[] { id });
        Toast($"Downloading {entries.Count:N0} pictures into {dlg.FolderName}.");
        RefreshQueuesSoon();
    }

    // ---- favourites ----

    /// <summary>Favourites on your accounts, one at a time. Danbooru now; the other sites with favourites sync in a later version.</summary>
    private async Task Favourite(List<Entry> entries)
    {
        var dan = entries.SelectMany(e => e.Copies).Where(c => c.Site == Site.Danbooru).ToList();
        if (!_accounts[Site.Danbooru].SignedIn) { Toast("Sign in to Danbooru (Settings → Accounts) to favourite.", true); return; }
        int done = 0, failed = 0;
        foreach (var p in dan)
        {
            try { await ((DanbooruClient)_sites[Site.Danbooru]).FavouriteAsync(p.Id, CancellationToken.None); done++; _db.AddFavs(new[] { p }); }
            catch (Exception e) { failed++; AppLog.Warn($"Favouriting Danbooru {p.Id}: {e.Message}"); }
        }
        _marks.Refresh(); View.InvalidateVisual();
        int notDan = entries.Count(e => e.Copies.All(c => c.Site != Site.Danbooru));
        Toast($"Favourited {done:N0} on Danbooru" + (failed > 0 ? $", {failed} failed (see the log)" : "") + (notDan > 0 ? $". {notDan:N0} aren't on Danbooru: favouriting on the other sites comes with favourites sync." : "."), failed > 0);
    }
}
