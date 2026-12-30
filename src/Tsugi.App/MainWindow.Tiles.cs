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
            _tickBar = TickHost;
            TickHost.Child = row;
        }
        _tickBar.Visibility = _ticked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _tickText!.Text = $"{_ticked.Count:N0} ticked";
        _tickText.Foreground = Ui.R("Accent");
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
            Add("Open in a new tab", () => OpenViewer(i, newTab: true));
            Add("Download (Save As…)", () => _ = SaveAs(e.Best));
        }
        Add(many.Count == 1 ? "Add to queue…" : $"Add {many.Count} to queue…", () => AddToQueue(many.Select(x => x.Best).ToList()));
        Add(many.Count == 1 ? "Favourite" : $"Favourite {many.Count}", () => _ = Favourite(many));
        if (many.Any(x => _marks.Favourited(x)))
            Add(many.Count == 1 ? "Remove from favourites" : $"Remove {many.Count(x => _marks.Favourited(x))} from favourites", () => _ = Unfavourite(many.SelectMany(x => x.Copies).Where(c => _marks.Favourited(c)).ToList()));
        if (many.Count == 1)
        {
            menu.Items.Add(new Separator());
            foreach (var c in e.Copies) { var cc = c; Add($"Open on {Sites.Name(c.Site)}", () => OpenPath(cc.PageUrl)); }
            Add("Copy link", () => { try { Clipboard.SetText(e.Best.PageUrl); Toast("Link copied."); } catch { } });
            if (_marks.Owned(e.Best) is { } own) Add("Show the file you have", () => ShowInExplorer(own));
            else if (_marks.Downloaded(e.Best) is { } dl) Add("Show the downloaded file", () => ShowInExplorer(dl));
        }
        // in a view of several saved tags: open or hide the saved tags this picture comes from
        var from = many.SelectMany(x => x.FromSearches).Distinct().Select(id => _searches.FirstOrDefault(s => s.Id == id)).Where(s => s is not null).Select(s => s!).ToList();
        if (from.Count > 0 && (_current?.SearchIds.Count ?? 0) > 1)
        {
            menu.Items.Add(new Separator());
            foreach (var st in from.Take(6))
            {
                var ss = st;
                var sub = new MenuItem { Header = $"Saved tag: {st.Name}" };
                var open = new MenuItem { Header = "Open it" }; open.Click += (_, _) => OpenSaved(ss); sub.Items.Add(open);
                var tab = new MenuItem { Header = "Open it in a new tab" }; tab.Click += (_, _) => OpenSaved(ss, true); sub.Items.Add(tab);
                if (_current?.IsAll == true)
                {
                    var hide = new MenuItem { Header = "Hide it from All saved tags" }; hide.Click += (_, _) => SetHiddenFromAll(new[] { ss }, true); sub.Items.Add(hide);
                }
                menu.Items.Add(sub);
            }
            if (_current?.IsAll == true && from.Count > 1)
                Add($"Hide all {from.Count} of these saved tags from All saved tags", () => SetHiddenFromAll(from, true));
        }
        menu.Items.Add(new Separator());
        Add(_ticked.Contains(e.Key) ? "Untick" : "Tick", () => { if (!_ticked.Add(e.Key)) _ticked.Remove(e.Key); UpdateTickBar(); View.InvalidateVisual(); });
        menu.IsOpen = true;
        Ui.LastMenu = menu;
    }

    private static void ShowInExplorer(string path) { try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } }

    // ---- the hover card (like Danbooru's) ----

    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _hoverLeave = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private Border? _hoverCard;
    private int _hoverIndex = -1, _hoverShown = -1;

    private void OnHover(int i)
    {
        _hoverTimer.Stop();
        // moving onto the card itself keeps it (the grid reports leaving its tile first)
        if (i < 0 && _hoverCard is { IsVisible: true }) { _hoverLeave.Tick -= HoverLeaveTick; _hoverLeave.Tick += HoverLeaveTick; _hoverLeave.Start(); return; }
        if (i != _hoverShown) HideHover();
        _hoverIndex = i;
        if (i < 0 || ViewerOpen || _settings.HoverDelayMs <= 0 || i == _hoverShown) return;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(150, _settings.HoverDelayMs));
        _hoverTimer.Tick -= HoverTick; _hoverTimer.Tick += HoverTick;
        _hoverTimer.Start();
    }

    private void HoverLeaveTick(object? s, EventArgs e)
    {
        _hoverLeave.Stop();
        if (_hoverCard is { IsMouseOver: true }) return;
        if (View.HoverIndex == _hoverShown && _hoverShown >= 0) return;
        HideHover();
    }

    private void HoverTick(object? s, EventArgs e)
    {
        _hoverTimer.Stop();
        int i = _hoverIndex;
        if (i < 0 || i >= View.Items.Count || View.HoverIndex != i || !IsActive) return;
        ShowHoverCard(View.Items[i], View.RectOf(i));
    }

    private void HideHover()
    {
        _hoverShown = -1;
        if (_hoverCard is not null) _hoverCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// The hover card: the post's details beside its tile (not the picture again: the tile shows it). It sits in the window,
    /// not a separate pop-up window, so it opens at once; move onto it to click its tags (click: search, middle-click or
    /// Ctrl+click: new tab, right-click: more).
    /// </summary>
    private void ShowHoverCard(Entry e, Rect tile)
    {
        var b = e.Best;
        var stack = new StackPanel();
        var head = new WrapPanel();
        foreach (var c in e.Copies)
        {
            var badge = new Border { Background = Ui.Brush(Sites.Colour(c.Site)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 0, 6, 4) };
            badge.Child = new TextBlock { Text = $"{Sites.Badge(c.Site)} {c.Id}", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
            head.Children.Add(badge);
        }
        stack.Children.Add(head);
        // which saved tags it's showing from (in a view of several)
        if (e.FromSearches.Count > 0 && (_current?.SearchIds.Count ?? 0) > 1)
        {
            var fromWrap = new WrapPanel { Margin = new Thickness(-3, 0, 0, 4) };
            fromWrap.Children.Add(new TextBlock { Text = "From", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Faint"), Margin = new Thickness(3, 2, 4, 0) });
            foreach (var id in e.FromSearches.Take(8))
                if (_searches.FirstOrDefault(x => x.Id == id) is { } ss)
                {
                    var link = new Border { Padding = new Thickness(3, 1, 3, 1), CornerRadius = new CornerRadius(3), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Click: open this saved tag · Middle-click or Ctrl+click: in a new tab",
                        Child = new TextBlock { Text = ss.Name, Foreground = Ui.R("Accent"), FontSize = 12.5 } };
                    link.MouseEnter += (_, _) => link.Background = Ui.R("Raised");
                    link.MouseLeave += (_, _) => link.Background = Brushes.Transparent;
                    link.MouseUp += (_, me) => { if (me.ChangedButton is MouseButton.Left or MouseButton.Middle) { me.Handled = true; HideHover(); OpenSaved(ss, WantsNewTab(me)); } };
                    fromWrap.Children.Add(link);
                }
            stack.Children.Add(fromWrap);
        }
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
            var wrap = new WrapPanel { Margin = new Thickness(-3, 0, 0, 0) };
            int cap = kind == TagKind.General ? 60 : 16;
            foreach (var t in l.Take(cap)) wrap.Children.Add(TagWord(t, kind, plain: true));
            if (l.Count > cap) wrap.Children.Add(new TextBlock { Text = $"+{l.Count - cap} more", Foreground = Ui.R("Faint"), FontSize = 12, Margin = new Thickness(3, 1, 0, 0) });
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

        if (_hoverCard is null)
        {
            _hoverCard = new Border { Width = 400, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 12),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
            _hoverCard.MouseLeave += (_, _) => { _hoverLeave.Tick -= HoverLeaveTick; _hoverLeave.Tick += HoverLeaveTick; _hoverLeave.Start(); };
            Panel.SetZIndex(_hoverCard, 50);
            Work.Children.Add(_hoverCard);
        }
        _hoverCard.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _hoverCard.MaxHeight = Math.Max(160, View.ActualHeight - 16);
        // beside the tile: to the right when there's room, else to the left; it may overlap the tile's edge so the mouse can reach it
        double x = tile.Right + 404 < View.ActualWidth ? tile.Right - 2 : Math.Max(0, tile.Left - 398);
        double y = Math.Max(4, Math.Min(tile.Top, View.ActualHeight - 300));
        _hoverCard.Margin = new Thickness(x, y, 0, 0);
        _hoverCard.Visibility = Visibility.Visible;
        _hoverShown = -1; for (int k = 0; k < View.Items.Count; k++) if (View.Items[k] == e) { _hoverShown = k; break; }
        // Gelbooru lists no tag types: fetch them, then refresh the card
        if (b.Site == Site.Gelbooru && b.Artists.Length == 0 && b.Characters.Length == 0)
            _ = Task.Run(async () =>
            {
                try { await _sites[Site.Gelbooru].DetailsAsync(b, CancellationToken.None); } catch { return; }
                Dispatcher.BeginInvoke(() => { if (_hoverCard?.IsVisible == true && _hoverShown >= 0 && _hoverShown < View.Items.Count && View.Items[_hoverShown] == e) ShowHoverCard(e, tile); });
            });
    }

    // ---- queues ----

    /// <summary>Asks which queue (or a new one), then adds the posts. Posts already in that queue are skipped and counted.</summary>
    private void AddToQueue(List<Post> posts, string? suggestedName = null)
    {
        if (posts.Count == 0) { Toast("Choose or tick pictures first."); return; }
        long? q = PickQueue(posts.Count, suggestedName, posts);
        if (q is not long id) return;
        int added = _db.AddToQueue(id, posts);
        Task.Run(() => _marks.RefreshQueued()).ContinueWith(_ => { View.InvalidateVisual(); if (ViewerOpen) UpdateViewerMarks(); }, TaskScheduler.FromCurrentSynchronizationContext());
        string name = _db.Queue(id)?.Name ?? "";
        Toast($"{added:N0} added to \"{name}\"" + (added < posts.Count ? $", {posts.Count - added:N0} already there" : "") + ".");
        foreach (var p in posts.Take(200)) Remember(new HistoryEntry { Kind = HistoryKind.Queued, Title = ShortTitle(p), Detail = name, Key = p.Key, Post = p });
        if (_settings.FavouriteOnSave && !_settings.NoFavouriteQueues.Contains(id)) FavouriteQuietly(posts);
        RefreshQueuesSoon();
    }

    /// <summary>The queue picker: one box, already focused. Typing narrows the queues; ↑ ↓ choose; Enter adds to the chosen one,
    /// or to the queue whose name you typed exactly, or makes a new queue with that name.</summary>
    private long? PickQueue(int count, string? suggestedName, List<Post>? posts = null)
    {
        long? pick = null;
        var queues = _db.Queues();
        var panel = new StackPanel { Width = 480 };
        // the queues these pictures are in already, each with a way to take them out
        var keys = posts?.Select(p => p.Key).ToList() ?? new();
        var inQueues = keys.Count is > 0 and <= 50 ? _db.QueuesOf(keys) : new();
        if (inQueues.Count > 0)
        {
            var box0 = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            box0.Children.Add(new TextBlock { Text = keys.Count == 1 ? "In these queues" : "Some are in these queues", FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var (qid, qname, state) in inQueues)
            {
                var row = new DockPanel { Height = 34, Margin = new Thickness(0, 0, 0, 2) };
                long id = qid;
                var rm = Ui.Btn("Remove", () => { }, "DangerGhost", "Take " + (keys.Count == 1 ? "it" : "them") + " out of this queue");
                rm.Click += (_, _) =>
                {
                    _db.RemoveItems(id, keys);
                    row.Visibility = Visibility.Collapsed;
                    Task.Run(() => _marks.RefreshQueued()).ContinueWith(_ => { View.InvalidateVisual(); if (ViewerOpen) UpdateViewerMarks(); }, TaskScheduler.FromCurrentSynchronizationContext());
                    RefreshQueuesSoon();
                    Toast($"Taken out of \"{qname}\".");
                };
                DockPanel.SetDock(rm, Dock.Right); row.Children.Add(rm);
                row.Children.Add(new TextBlock { Text = "\uE73E", FontFamily = Ui.Icons, Foreground = Ui.R("Ok"), Width = 24, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = qname + (state switch { ItemState.Done => "  · downloaded", ItemState.Skipped => "  · skipped", ItemState.Failed => "  · failed", _ => "  · waiting" }), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                box0.Children.Add(new Border { Child = row, Padding = new Thickness(10, 0, 6, 0), CornerRadius = new CornerRadius(6), Background = Ui.R("Raised") });
            }
            box0.Children.Add(new TextBlock { Text = "Add to another:", Foreground = Ui.R("Sec"), Margin = new Thickness(0, 10, 0, 0) });
            panel.Children.Add(box0);
        }
        panel.Children.Add(Ui.Note($"{Human.Count(count, "picture", "pictures")} to add. Type to find a queue, or a new name to make one; ↑ ↓ choose, Enter adds."));
        var box = new TextBox { Text = "", Padding = new Thickness(32, 0, 10, 0), Height = 36 };
        var boxWrap = new Grid { Margin = new Thickness(0, 6, 0, 8) };
        boxWrap.Children.Add(Ui.WithHint(box, "      Find or name a queue…"));
        boxWrap.Children.Add(new TextBlock { Text = "\uE721", FontFamily = Ui.Icons, FontSize = 12, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0), IsHitTestVisible = false });
        panel.Children.Add(boxWrap);
        var list = new StackPanel();
        var scroll = new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(scroll);
        var rows = new List<(Border row, Func<long> choose)>();
        int sel = 0;

        void Mark()
        {
            for (int k = 0; k < rows.Count; k++) rows[k].row.Background = k == sel ? Ui.R("Raised2") : Brushes.Transparent;
            if (sel >= 0 && sel < rows.Count) rows[sel].row.BringIntoView();
        }
        Border Row(string glyph, string name, string right, Func<long> choose, bool accent = false)
        {
            var dp = new DockPanel();
            var g = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 12, Width = 24, Foreground = accent ? Ui.R("Accent") : Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(g, Dock.Left); dp.Children.Add(g);
            var c = new TextBlock { Text = right, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12 };
            DockPanel.SetDock(c, Dock.Right); dp.Children.Add(c);
            dp.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = accent ? Ui.R("Accent") : Ui.R("Text") });
            var b = new Border { Child = dp, Height = 34, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            int index = rows.Count;
            b.MouseEnter += (_, _) => { sel = index; Mark(); };
            b.MouseLeftButtonUp += (_, _) => { pick = choose(); Dialog.CloseFor(b); };
            rows.Add((b, choose));
            return b;
        }
        long Make(string n) => queues.FirstOrDefault(q => q.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Id ?? _db.AddQueue(n, Path.Combine(_settings.DownloadsDir, FileNames.Safe(n)));

        void Fill()
        {
            list.Children.Clear(); rows.Clear();
            string f = box.Text.Trim();
            var exact = queues.FirstOrDefault(q => q.Name.Equals(f, StringComparison.OrdinalIgnoreCase));
            if (f.Length > 0 && exact is null) list.Children.Add(Row("\uE710", $"Make the queue \"{f}\"", "new", () => Make(f), accent: true));
            var matches = queues.Where(q => f.Length == 0 || q.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(q => exact is not null && q.Id == exact.Id).ThenByDescending(q => f.Length > 0 && q.Name.StartsWith(f, StringComparison.OrdinalIgnoreCase)).ThenBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var q in matches)
            {
                long id = q.Id;
                list.Children.Add(Row(q.Pinned ? "\uE718" : "\uE8FD", q.Name, Human.Count(q.Count, "item", "items"), () => id));
            }
            if (queues.Count == 0 && f.Length == 0) list.Children.Add(Ui.Note("No queues yet: type a name and press Enter to make one."));
            sel = 0; Mark();
        }
        box.TextChanged += (_, _) => Fill();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { if (rows.Count > 0) { sel = Math.Min(rows.Count - 1, sel + 1); Mark(); } e.Handled = true; }
            else if (e.Key == Key.Up) { if (rows.Count > 0) { sel = Math.Max(0, sel - 1); Mark(); } e.Handled = true; }
            else if (e.Key == Key.Enter)
            {
                string f = box.Text.Trim();
                var exact = queues.FirstOrDefault(q => q.Name.Equals(f, StringComparison.OrdinalIgnoreCase));
                if (exact is not null && (sel == 0 || rows.Count == 0)) pick = exact.Id;
                else if (sel >= 0 && sel < rows.Count) pick = rows[sel].choose();
                else if (f.Length > 0) pick = Make(f);
                else return;
                e.Handled = true;
                Dialog.CloseFor(box);
            }
        };
        Fill();
        box.Loaded += (_, _) => { box.Focus(); Keyboard.Focus(box); };
        Dialog.Custom(this, "Add to a queue", panel, null, "Cancel");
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
        try { p = await _sites[p.Site].ForSavingAsync(p, CancellationToken.None); } catch { }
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
            Remember(new HistoryEntry { Kind = HistoryKind.Download, Title = Path.GetFileName(path), Detail = Path.GetDirectoryName(path) ?? "", Key = p.Key, Post = p, Data = path });
            if (_settings.FavouriteOnSave) FavouriteQuietly(new() { p });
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
        if (_settings.FavouriteOnSave) FavouriteQuietly(entries.Select(e => e.Best).ToList());
        Toast($"Downloading {entries.Count:N0} pictures into {dlg.FolderName}.");
        RefreshQueuesSoon();
    }

    // ---- favourites ----

    /// <summary>Favourites the pictures on your accounts: every site each one is on where Tsugi can favourite for you.</summary>
    private async Task Favourite(List<Entry> entries)
    {
        var posts = entries.SelectMany(e => e.Copies).ToList();
        var can = posts.Where(p => _sites[p.Site].CanFavourite).ToList();
        if (can.Count == 0)
        {
            Toast("Sign in to favourite: Settings → Accounts (Danbooru with its API key; Gelbooru and Zerochan through their websites).", true);
            return;
        }
        var (done, failed) = await FavouriteAsync(can);
        var sitesDone = can.Select(p => Sites.Name(p.Site)).Distinct();
        int none = entries.Count(e => e.Copies.All(c => !_sites[c.Site].CanFavourite));
        Toast($"Favourited {done:N0} on {string.Join(", ", sitesDone)}" + (failed > 0 ? $", {failed} failed (see the log)" : "") + (none > 0 ? $". {none:N0} are only on sites you aren't signed in to favourite on." : "."), failed > 0);
    }

    /// <summary>Takes the pictures out of your favourites on every site they're on where Tsugi can change favourites.</summary>
    private async Task Unfavourite(List<Post> posts)
    {
        var can = posts.Where(p => _sites[p.Site].CanFavourite).ToList();
        if (can.Count == 0) { Toast("Sign in to change favourites: Settings → Accounts.", true); return; }
        int done = 0, failed = 0;
        foreach (var p in can)
        {
            try
            {
                await _sites[p.Site].UnfavouriteAsync(p.Id, CancellationToken.None);
                done++;
                _db.RemoveFavs(new[] { p });
                _marks.RemoveFav(p);
                Remember(new HistoryEntry { Kind = HistoryKind.Unfavourite, Title = ShortTitle(p), Detail = Sites.Name(p.Site), Key = p.Key, Post = p });
            }
            catch (Exception e) { failed++; AppLog.Warn($"Removing the favourite {Sites.Name(p.Site)} {p.Id}: {e.Message}"); }
        }
        View.InvalidateVisual();
        if (ViewerOpen && CurPost is { } cur) ShowInViewer(_vIndex);
        Toast($"Removed {done:N0} from your favourites on {string.Join(", ", can.Select(p => Sites.Name(p.Site)).Distinct())}" + (failed > 0 ? $", {failed} failed (see the log)." : "."), failed > 0);
    }

    /// <summary>Favourites in the background (after a download or adding to a queue), saying only if something goes wrong.</summary>
    private void FavouriteQuietly(List<Post> posts)
    {
        var can = posts.Where(p => _sites[p.Site].CanFavourite && !_marks.Favourited(p)).ToList();
        if (can.Count == 0) return;
        _ = FavouriteAsync(can).ContinueWith(t => { if (t.Exception is null && t.Result.failed > 0) Toast($"{t.Result.failed} couldn't be favourited (see the log).", true); }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private async Task<(int done, int failed)> FavouriteAsync(List<Post> posts)
    {
        int done = 0, failed = 0;
        foreach (var p in posts)
        {
            try
            {
                await _sites[p.Site].FavouriteAsync(p.Id, CancellationToken.None);
                done++;
                _db.AddFavs(new[] { p });
                _marks.AddFav(p);
                Remember(new HistoryEntry { Kind = HistoryKind.Favourite, Title = ShortTitle(p), Detail = Sites.Name(p.Site), Key = p.Key, Post = p });
            }
            catch (Exception e) { failed++; AppLog.Warn($"Favouriting {Sites.Name(p.Site)} {p.Id}: {e.Message}"); }
        }
        View.InvalidateVisual();
        if (ViewerOpen) UpdateViewerMarks();
        return (done, failed);
    }
}
