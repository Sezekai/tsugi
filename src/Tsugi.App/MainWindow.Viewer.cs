using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;
using Tsugi.Data.Boorus;

namespace Tsugi.App;

/// <summary>Copies a playing video's newest frame into a bitmap the viewer can draw.</summary>
public sealed class FrameSink
{
    private byte[]? _buf;
    private WriteableBitmap? _wb;
    public WriteableBitmap? Bitmap => _wb;
    public WriteableBitmap? Update(VideoEngine e)
    {
        if (!e.CopyFrame(ref _buf, out int w, out int h) || _buf is null || w <= 0 || h <= 0) return _wb;
        if (_wb is null || _wb.PixelWidth != w || _wb.PixelHeight != h) _wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        _wb.WritePixels(new Int32Rect(0, 0, w, h), _buf, w * 4, 0);
        return _wb;
    }
    public void Clear() { _wb = null; }
}

/// <summary>
/// The viewer: the picture full size (sample first, then the original), with a right-hand panel holding everything the site's
/// own page shows: tags by kind, information, each site's copy, the artist's names and links, comments, notes over the picture,
/// and pools / parent-child sets as a strip under it. Keys: ← → next, ↑ ↓ zoom, D download, Q queue, V favourite, N notes.
/// </summary>
public partial class MainWindow
{
    private int _vIndex = -1;
    private int _vCopy;                 // which site's copy the panel shows
    private ViewerStage? _vStage;
    private Canvas? _vNotes;
    private StackPanel? _vPanel;
    private Border? _vPanelHost;
    private Border? _vStripHost;
    private StackPanel? _vStripTabs;
    private StackPanel? _vStripRow;
    private ScrollViewer? _vStripScroll;
    private Slider? _vStripSlider;
    private GridSplitter? _vStripSplit;
    private ColumnDefinition? _vStripColDef;
    private string _vStripKey = "";
    private string _vPanelKey = "";
    private string _vStripTab = "";
    private readonly Dictionary<string, (string label, List<Post> posts)> _vSets = new();
    private ViewState? _vHereView;
    private Button? _vFavBtn, _vQueueBtn;

    /// <summary>The Favourite and Add to queue buttons show whether this picture is a favourite (red heart, "Favourited") and in a
    /// queue (green, a tick, "In queue").</summary>
    private void UpdateViewerMarks()
    {
        if (VEntry is not { } e) return;
        bool fav = _marks.Favourited(e);
        bool queued = _marks.InQueue(e);
        void Set(Button? b, bool on, string glyphOn, string glyphOff, string textOn, string textOff, Brush? bg, Brush? fg, Brush? glyphFg)
        {
            if (b?.Content is not StackPanel sp || sp.Children.Count < 2) return;
            ((TextBlock)sp.Children[0]).Text = on ? glyphOn : glyphOff;
            ((TextBlock)sp.Children[0]).Foreground = on && glyphFg is not null ? glyphFg : (Brush)Ui.R("Text");
            ((TextBlock)sp.Children[1]).Text = on ? textOn : textOff;
            ((TextBlock)sp.Children[1]).Foreground = on && fg is not null ? fg : (Brush)Ui.R("Text");
            if (on && bg is not null) { b.Background = bg; b.BorderBrush = bg; } else { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.BorderBrushProperty); }
        }
        var red = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x5A));
        Set(_vFavBtn, fav, "\uEB52", "\uEB51", "Favourited", "Favourite", null, null, red);
        var green = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B));
        Set(_vQueueBtn, queued, "\uE73E", "\uE710", "In queue", "Add to queue", green, Brushes.White, Brushes.White);
    }
    /// <summary>The strip hidden with P: stays hidden until P again or the viewer closes.</summary>
    private bool _vStripOff;

    private void ToggleStrip()
    {
        _vStripOff = !_vStripOff;
        if (_vStripOff) HideStrip();
        else if (CurPost is { } p && _vSets.Count > 0) { _vStripKey = ""; ShowStripTabs(p); }
        Toast(_vStripOff ? "Strip hidden (P shows it again)." : _vSets.Count > 0 ? "Strip shown." : "This picture has no pools or parent and children.");
    }

    /// <summary>Ctrl+← →: the previous or next picture of the set showing in the strip (parent and children, or a pool).</summary>
    private void StripStep(int by)
    {
        if (CurPost is not { } p || !_vSets.TryGetValue(_vStripTab, out var set) || set.posts.Count == 0) { Toast("This picture has no pools or parent and children."); return; }
        int at = set.posts.FindIndex(x => x.Key == p.Key || VEntry?.Copies.Any(c => c.Key == x.Key) == true);
        int to = at < 0 ? (by > 0 ? 0 : set.posts.Count - 1) : at + by;
        if (to < 0 || to >= set.posts.Count) { Toast(by > 0 ? "That's the last one." : "That's the first one."); return; }
        var target = set.posts[to];
        // already in this set's view: move within it; otherwise open the set (Back returns)
        if (_current is { Kind: "set" } cv && cv.Title == set.label && View.Items.ToList().FindIndex(en => en.Copies.Any(c => c.Key == target.Key)) is int i and >= 0) { ShowInViewer(i); return; }
        OpenPostsInViewer(set.posts, target, set.label);
    }

    /// <summary>Alt+↑ ↓: the strip's previous or next tab (each pool, and parent and children).</summary>
    private void StripTabStep(int by)
    {
        if (CurPost is not { } p || _vSets.Count < 2) { Toast(_vSets.Count == 1 ? "This picture is in one set only." : "This picture has no pools or parent and children."); return; }
        var keys = _vSets.Keys.ToList();
        int i = Math.Max(0, keys.IndexOf(_vStripTab));
        _vStripTab = keys[(i + by + keys.Count) % keys.Count];
        if (_vStripOff) { _vStripOff = false; }
        ShowStripTabs(p);
        Toast(_vSets[_vStripTab].label);
    }
    private Grid? _vVideoBar;
    private TextBlock? _vTime, _vCounter;
    private Button? _vPlay;
    private VideoEngine? _vVideo;
    private readonly FrameSink _vSink = new();
    private GifFrames? _vGif;
    private DispatcherTimer? _vTick;
    private CancellationTokenSource? _vCts;
    private List<Note> _vNoteList = new();
    private string? _vFile;

    private bool ViewerOpen => ViewerHost.Visibility == Visibility.Visible;

    private void BuildViewer()
    {
        if (_vStage is not null) return;
        // columns: the sets strip (pools, parent and children) on the left, its handle, the picture, the side panel
        var g = new Grid();
        _vStripColDef = new ColumnDefinition { Width = new GridLength(0) };
        g.ColumnDefinitions.Add(_vStripColDef);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 200 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        g.RowDefinitions.Add(new RowDefinition { MinHeight = 120 });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // top: close, position, actions
        var top = new DockPanel { Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        var close = Ui.IconBtn("\uE72B", CloseViewer, "Back (Esc, mouse back)");
        DockPanel.SetDock(close, Dock.Left); top.Children.Add(close);
        _vCounter = new TextBlock { Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(_vCounter, Dock.Left); top.Children.Add(_vCounter);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Button Act(string glyph, string label, Action a, string tip, bool primary = false)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Ui.Icons, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) });
            sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = sp, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0) };
            if (primary) b.Style = Ui.S("Primary");
            b.Click += (_, _) => a();
            actions.Children.Add(b);
            return b;
        }
        Act("\uE896", "Download", () => { if (VEntry is { } e) _ = SaveAs(e.Best); }, "Save the original with the Save As dialog (D)", true);
        _vQueueBtn = Act("\uE710", "Add to queue", () => { if (VEntry is { } e) AddToQueue(new() { e.Best }); }, "Add to a download queue, or see and change the queues it's in (Q)");
        _vFavBtn = Act("\uEB51", "Favourite", () =>
        {
            if (VEntry is not { } e) return;
            var favs = e.Copies.Where(c => _marks.Favourited(c)).ToList();
            var t = favs.Count > 0 ? Unfavourite(favs) : Favourite(new() { e });
            t.ContinueWith(_ => UpdateViewerMarks(), TaskScheduler.FromCurrentSynchronizationContext());
        }, "Favourite on your accounts, or click again to take it out (V)");
        Act("\uE774", "Open on site", () => { if (CurPost is { } p) OpenPath(p.PageUrl); }, "Open this post on the site");
        Act("\uE8A9", "Panel", ToggleViewerPanel, "Show or hide the side panel (H)");
        top.Children.Add(actions);
        Grid.SetColumnSpan(top, 4);
        g.Children.Add(top);

        _vStage = new ViewerStage();
        _vStage.DoubleClicked += () => { if (_vStage.Fitted) _vStage.Actual(); else _vStage.Fit(); };
        _vStage.ZoomChanged += DrawNotes;
        _vNotes = new Canvas { ClipToBounds = true, IsHitTestVisible = true };
        var stageHost = new Grid { Background = Ui.R("Stage") };
        stageHost.Children.Add(_vStage);
        stageHost.Children.Add(_vNotes);
        stageHost.SizeChanged += (_, _) => DrawNotes();
        Grid.SetRow(stageHost, 1); Grid.SetColumn(stageHost, 2);
        g.Children.Add(stageHost);

        // video controls
        _vVideoBar = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(12, 4, 12, 4) };
        var vrow = new DockPanel();
        _vPlay = Ui.IconBtn("\uE769", () => _vVideo?.TogglePause(), "Play or pause (Space)");
        DockPanel.SetDock(_vPlay, Dock.Left); vrow.Children.Add(_vPlay);
        var vol = new Slider { Width = 110, Minimum = 0, Maximum = 100, Value = _settings.Volume, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Volume (↑ ↓ while a video shows)" };
        vol.ValueChanged += (_, e) => { _settings.Volume = (int)e.NewValue; if (_vVideo is not null) _vVideo.Volume = _settings.Volume; _settings.Save(); };
        DockPanel.SetDock(vol, Dock.Right); vrow.Children.Add(vol);
        var mute = new CheckBox { Content = "Mute", IsChecked = _settings.ViewerMuted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
        mute.Click += (_, _) => { _settings.ViewerMuted = mute.IsChecked == true; if (_vVideo is not null) _vVideo.Muted = _settings.ViewerMuted; _settings.Save(); };
        DockPanel.SetDock(mute, Dock.Right); vrow.Children.Add(mute);
        _vTime = new TextBlock { Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        DockPanel.SetDock(_vTime, Dock.Right); vrow.Children.Add(_vTime);
        var seek = new Slider { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true };
        seek.PreviewMouseUp += (_, _) => { if (_vVideo is { LengthSec: > 0 } v) v.Seek(seek.Value * v.LengthSec); };
        seek.Tag = "seek";
        vrow.Children.Add(seek);
        _vVideoBar.Children.Add(vrow);
        _vVideoBar.Tag = seek;
        Grid.SetRow(_vVideoBar, 2); Grid.SetColumn(_vVideoBar, 2);
        g.Children.Add(_vVideoBar);

        // pools and parent/child sets, on the left: a tab for each, a column of pictures, a slider (and the wheel) to move
        // along it, and a handle on its right edge to make it wider or narrower
        _vStripSplit = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Cursor = Cursors.SizeWE, Visibility = Visibility.Collapsed, ToolTip = "Drag to make the strip wider or narrower" };
        _vStripSplit.DragCompleted += (_, _) => { if (_vStripColDef is not null) { _settings.StripHeight = Math.Clamp(_vStripColDef.ActualWidth, 120, 600); _vStripColDef.Width = new GridLength(_settings.StripHeight); _settings.Save(); FitStripPictures(); } };
        Grid.SetColumn(_vStripSplit, 1); Grid.SetRow(_vStripSplit, 1); Grid.SetRowSpan(_vStripSplit, 2);
        g.Children.Add(_vStripSplit);
        var stripDock = new DockPanel();
        _vStripTabs = new StackPanel { Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(_vStripTabs, Dock.Top); stripDock.Children.Add(_vStripTabs);
        _vStripSlider = new Slider { Style = Ui.S("VSlider"), Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, IsDirectionReversed = true, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Move along the set (or use the mouse wheel over the pictures)" };
        DockPanel.SetDock(_vStripSlider, Dock.Right); stripDock.Children.Add(_vStripSlider);
        _vStripRow = new StackPanel { Orientation = Orientation.Vertical };
        _vStripRow.SizeChanged += (_, e) => { if (e.WidthChanged) FitStripPictures(); };
        _vStripScroll = new ScrollViewer { Content = _vStripRow, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        bool syncing = false;
        _vStripScroll.ScrollChanged += (_, _) => { syncing = true; _vStripSlider.Maximum = Math.Max(0.0001, _vStripScroll.ScrollableHeight); _vStripSlider.Value = _vStripScroll.VerticalOffset; _vStripSlider.Visibility = _vStripScroll.ScrollableHeight > 1 ? Visibility.Visible : Visibility.Collapsed; syncing = false; };
        _vStripSlider.ValueChanged += (_, e) => { if (!syncing) _vStripScroll.ScrollToVerticalOffset(e.NewValue); };
        _vStripScroll.PreviewMouseWheel += (_, e) => { _vStripScroll.ScrollToVerticalOffset(_vStripScroll.VerticalOffset - e.Delta * 1.2); e.Handled = true; };
        stripDock.Children.Add(_vStripScroll);
        _vStripHost = new Border { Child = stripDock, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(12, 10, 8, 10), Visibility = Visibility.Collapsed };
        _vStripHost.SizeChanged += (_, _) => FitStripPictures();
        Grid.SetColumn(_vStripHost, 0); Grid.SetRow(_vStripHost, 1); Grid.SetRowSpan(_vStripHost, 2);
        g.Children.Add(_vStripHost);

        // the side panel
        _vPanel = new StackPanel { Margin = new Thickness(18, 6, 18, 18) };
        _vPanelHost = new Border { Width = 360, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = new ScrollViewer { Content = _vPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        Grid.SetColumn(_vPanelHost, 3); Grid.SetRow(_vPanelHost, 1); Grid.SetRowSpan(_vPanelHost, 2);
        g.Children.Add(_vPanelHost);

        ViewerHost.Children.Add(g);
        _vGif = new GifFrames(() => Dispatcher.BeginInvoke(() => { })) { Limit = 1, CapSec = 0, MaxFrames = 2000, BudgetPerGif = 400L << 20 };
        _vTick = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => ViewerTick(), Dispatcher);
        ThreadPool.QueueUserWorkItem(_ => { VideoEngine.Warm(); AudioDevice.Start(); });
    }

    private Entry? VEntry => _vIndex >= 0 && _vIndex < View.Items.Count ? View.Items[_vIndex] : null;
    private Post? CurPost => VEntry is { } e ? e.Copies[Math.Clamp(_vCopy, 0, e.Copies.Count - 1)] : null;

    /// <summary>Opens the viewer on a tile: a step in this tab's history, so Back (or Esc) returns to the grid.</summary>
    private void OpenViewer(int i, bool newTab = false)
    {
        if (i < 0 || i >= View.Items.Count || _current is null) return;
        if (newTab) { OpenPostsInViewer(View.Items[i].Copies, View.Items[i].Best, ShortTitle(View.Items[i].Best), true); return; }
        Navigate(new Place { View = _current, Viewer = i, Offset = View.Offset, Selected = i });
    }

    private void OpenViewerHere(int i)
    {
        if (i < 0 || i >= View.Items.Count) return;
        HideHover();
        BuildViewer();
        bool was = ViewerOpen;
        ViewerHost.Visibility = Visibility.Visible;
        _vPanelHost!.Visibility = _settings.ViewerPanel ? Visibility.Visible : Visibility.Collapsed;
        if (!was) _vStripKey = "";
        ShowInViewer(i);
        _vTick!.Start();
    }

    /// <summary>Esc, the ← button or mouse back: back to the grid (a step back in the tab when that's where you came from).</summary>
    private void CloseViewer()
    {
        if (!ViewerOpen) return;
        if (_tab.Here.Viewer >= 0 && _tab.Back.Count > 0 && _tab.Back[^1].Screen == "Browse" && _tab.Back[^1].View == _tab.Here.View && _tab.Back[^1].Viewer < 0) { GoBack(); return; }
        int at = _vIndex;
        _tab.Here.Viewer = -1;
        CloseViewerHere();
        if (at >= 0 && at < View.Items.Count) { View.SelectedIndex = at; View.Reveal(at); }
        BuildTabs();
    }

    private void CloseViewerHere()
    {
        if (!ViewerOpen) return;
        _vHereView = null;
        _vStripOff = false;
        _vCts?.Cancel();
        _vVideo?.Stop();
        _vGif?.Clear();
        _vTick?.Stop();
        ViewerHost.Visibility = Visibility.Collapsed;
        View.Focus();
    }

    /// <summary>Shows some posts (a pool, a parent and its children, one from the history) as their own view, in the viewer.</summary>
    private void OpenPostsInViewer(List<Post> posts, Post at, string title, bool newTab = false, string subtitle = "")
    {
        var entries = Blend.Merge(posts);
        int idx = Math.Max(0, entries.FindIndex(x => x.Copies.Any(c => c.Key == at.Key)));
        // a set keeps its own order (a pool's page order, a parent before its children)
        var v = new ViewState { Kind = "set", Title = title, Subtitle = subtitle, Fixed = entries, Sort = new(), Loaded = true, All = entries };
        Go(v, newTab, idx);
    }

    private static string ShortTitle(Post p) =>
        p.Characters.Length > 0 ? string.Join(", ", p.Characters.Take(2).Select(t => t.Replace('_', ' '))) + (p.Artists.Length > 0 ? " by " + p.Artists[0].Replace('_', ' ') : "")
        : p.Artists.Length > 0 ? "By " + p.Artists[0].Replace('_', ' ') : p.Copyrights.Length > 0 ? p.Copyrights[0].Replace('_', ' ') : $"{Sites.Name(p.Site)} #{p.Id}";

    private void ToggleViewerPanel()
    {
        _settings.ViewerPanel = !_settings.ViewerPanel; _settings.Save();
        if (_vPanelHost is not null) _vPanelHost.Visibility = _settings.ViewerPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowInViewer(int i, int copy = 0)
    {
        if (i < 0 || i >= View.Items.Count) return;
        _vCts?.Cancel();
        _vCts = new CancellationTokenSource();
        var ct = _vCts.Token;
        _vIndex = i; _vCopy = copy;
        if (_tab.Here.View == _current) _tab.Here.Viewer = i;
        var e = View.Items[i];
        var p = CurPost!;
        _marks.MarkSeen(new[] { e });
        Remember(new HistoryEntry { Kind = HistoryKind.Viewed, Title = ShortTitle(p), Key = e.Best.Key, Post = e.Best, Detail = $"{Sites.Name(p.Site)} #{p.Id}" + (_current?.TabTitle is { Length: > 0 } from ? "  ·  in " + from : "") });
        _vVideo?.Stop(); _vSink.Clear(); _vGif?.Clear(); _vFile = null;
        _vNoteList = new(); DrawNotes();
        _vCounter!.Text = $"{i + 1:N0} of {View.Items.Count:N0}" + (_current?.Feed is { AllDone: false } ? "+" : "") + (_current is { Kind: "set" } sv ? "  ·  " + sv.Title : "");
        // the thumbnail at once, then the sample, then the original
        _vStage!.Show(_thumbs.Get(p), p.Width, p.Height, resetView: true);
        _vVideoBar!.Visibility = p.Kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        BuildViewerPanel(e, p, null, null, null, null, null);
        UpdateViewerMarks();
        // the strip stays while the next picture's sets load (it's replaced when they arrive), with this picture marked;
        // inside a set, the set itself is in the strip from the start
        if (_current is { Kind: "set", Fixed: { } setItems } here && _vHereView != here)
        {
            _vHereView = here;
            _vSets.Clear(); _vStripKey = "";
            _vSets["here"] = (here.Title, setItems.Select(x => x.Best).ToList());
            _vStripTab = "here";
            ShowStripTabs(p);
        }
        else
        {
            if (_current is not { Kind: "set" } && _vHereView is not null) { _vHereView = null; _vSets.Remove("here"); if (_vSets.Count == 0) HideStrip(); else ShowStripTabs(p); }
            // the strip stays only while this picture belongs to a set it shows; otherwise it goes (and comes back if this
            // picture has sets of its own, once they've loaded)
            if (_vSets.Values.Any(set => set.posts.Any(x => VEntry?.Copies.Any(c => c.Key == x.Key) == true || x.Key == p.Key))) MarkStrip(p);
            else { _vSets.Clear(); HideStrip(); }
        }
        _ = LoadViewerAsync(e, p, ct);
        // keep loading ahead in live searches
        if (i > View.Items.Count - 20) _ = LoadMoreAsync();
    }

    private string ViewerCacheDir => Path.Combine(_settings.CacheDir, "viewer");

    private async Task LoadViewerAsync(Entry e, Post p, CancellationToken ct)
    {
        try
        {
            if (p.FileUrl.Length == 0 || (p.Site == Site.Zerochan && p.FileSize == 0)) { p = await _sites[p.Site].DetailsAsync(p, ct); }
            if (p.Site == Site.Gelbooru && p.Artists.Length == 0) { try { await _sites[p.Site].DetailsAsync(p, ct); } catch { } }
            if (ct.IsCancellationRequested) return;
            BuildViewerPanel(e, p, null, null, null, null, null);

            // a file you already have or downloaded shows straight from disk
            string? local = _marks.Owned(p) ?? _marks.Downloaded(p);
            if (p.Kind == MediaKind.Image)
            {
                if (local is null && p.SampleUrl.Length > 0 && p.SampleUrl != p.FileUrl)
                {
                    string sample = await FetchToCache(p, p.SampleUrl, "s", ct);
                    if (ct.IsCancellationRequested) return;
                    var sb = await Task.Run(() => Thumbs.Decode(sample, 0), ct);
                    if (sb is not null && !ct.IsCancellationRequested) _vStage!.Show(sb, p.Width, p.Height, resetView: false);
                }
                if (_settings.LoadOriginals || local is not null)
                {
                    string file = local ?? await FetchToCache(p, p.DownloadUrl, "o", ct);
                    if (ct.IsCancellationRequested) return;
                    var ob = await Task.Run(() => Thumbs.Decode(file, 0), ct);
                    if (ob is not null && !ct.IsCancellationRequested) { _vStage!.Show(ob, p.Width > 0 ? p.Width : ob.PixelWidth, p.Height > 0 ? p.Height : ob.PixelHeight, resetView: false); _vFile = file; }
                }
            }
            else if (p.Kind == MediaKind.Gif)
            {
                string file = local ?? await FetchToCache(p, p.DownloadUrl, "o", ct);
                if (ct.IsCancellationRequested) return;
                _vFile = file;
                _vGif!.SetWanted(new() { (GifId(p), file, Math.Max(1, p.Width), Math.Max(1, p.Height)) });
            }
            else
            {
                string file = local ?? await FetchToCache(p, p.DownloadUrl, "o", ct);
                if (ct.IsCancellationRequested) return;
                _vFile = file;
                _vVideo ??= MakeVideo();
                _vVideo.Volume = _settings.Volume;
                _vVideo.Play(GifId(p), file, 0, _settings.ViewerMuted, 3840, 2160, false, srcPixels: (long)p.Width * p.Height);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Toast("The full picture didn't load: " + ex.Message, true); }

        // the panel's extras: comments, notes, pools, family, artist
        try
        {
            var client = _sites[p.Site];
            var notesT = p.HasNotes || p.Site != Site.Gelbooru ? client.NotesAsync(p.Id, ct) : Task.FromResult(new List<Note>());
            var commentsT = client.CommentsAsync(p.Id, ct);
            var poolsT = client.PoolsAsync(p.Id, ct);
            var familyT = p.ParentId.HasValue || p.HasChildren ? client.FamilyAsync(p, ct) : Task.FromResult(new List<Post>());
            var artistT = p.Artists.Length > 0 && _sites[Site.Danbooru] is DanbooruClient dc
                ? (p.Site == Site.Danbooru ? dc.ArtistAsync(p.Artists[0], ct) : ArtistElsewhere(dc, p.Artists[0], ct))
                : Task.FromResult<ArtistInfo?>(null);
            List<Note>? notes = null; List<Comment>? comments = null; List<PoolInfo>? pools = null; List<Post>? family = null; ArtistInfo? artist = null;
            try { notes = await notesT; } catch { }
            try { comments = await commentsT; } catch { }
            try { pools = await poolsT; } catch { }
            try { family = await familyT; } catch { }
            try { artist = await artistT; } catch { }
            if (ct.IsCancellationRequested) return;
            _vNoteList = notes ?? new();
            DrawNotes();
            BuildViewerPanel(e, p, comments, notes, pools, family, artist);
            BuildStrip(p, pools ?? new(), family ?? new(), ct);
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<ArtistInfo?> ArtistElsewhere(DanbooruClient dc, string tag, CancellationToken ct)
    {
        var a = await dc.ArtistAsync(tag, ct);
        if (a is not null) return a;
        var name = await dc.ArtistByAnyNameAsync(TagMatcher.Bare(tag), ct);
        return name is null ? null : await dc.ArtistAsync(name, ct);
    }

    private static long GifId(Post p) => ((long)p.Site << 48) ^ p.Id;

    private VideoEngine MakeVideo()
    {
        var v = new VideoEngine { Loop = true };
        v.FailedToPlay += _ => Dispatcher.BeginInvoke(() => Toast($"This video can't be played: {v.Error}.", true));
        return v;
    }

    /// <summary>Downloads a file for the viewer into Cache\viewer (kept for a while, so going back is quick).</summary>
    private async Task<string> FetchToCache(Post p, string url, string kind, CancellationToken ct)
    {
        string ext = Post.ExtOf(url, p.DownloadExt.Length > 0 ? p.DownloadExt : "jpg");
        string path = Path.Combine(ViewerCacheDir, $"{(int)p.Site}-{p.Id}-{kind}.{ext}");
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(ViewerCacheDir);
        var tmp = new Post
        {
            Site = p.Site, Id = p.Id, FileUrl = url, Ext = ext, Md5 = kind == "o" && url == p.FileUrl ? p.Md5 : "", FileSize = kind == "o" && url == p.FileUrl ? p.FileSize : 0,
        };
        await _downloader.DownloadFileAsync(tmp, path, null, ct);
        TrimViewerCacheSoon();
        return path;
    }

    // keeping Cache\viewer under 1 GB means listing every file in it (slow on a big folder on a hard drive): done in the
    // background, at most once a minute
    private long _viewerTrimmedAt = long.MinValue;
    private void TrimViewerCacheSoon()
    {
        long now = Environment.TickCount64;
        if (now - _viewerTrimmedAt < 60000) return;
        _viewerTrimmedAt = now;
        _ = Task.Run(TrimViewerCache);
    }

    private void TrimViewerCache()
    {
        try
        {
            var files = new DirectoryInfo(ViewerCacheDir).GetFiles().OrderByDescending(f => f.LastAccessTimeUtc).ToList();
            long total = 0;
            foreach (var f in files) { total += f.Length; if (total > 1L << 30) { try { f.Delete(); } catch { } } }
        }
        catch { }
    }

    private void ViewerTick()
    {
        if (!ViewerOpen) return;
        var p = CurPost;
        if (p is null) return;
        if (p.Kind == MediaKind.Video && _vVideo is not null)
        {
            var wb = _vSink.Update(_vVideo);
            if (wb is not null) _vStage!.Frame(wb);
            if (_vTime is not null) _vTime.Text = $"{Human.Clock(_vVideo.PositionSec)} / {Human.Clock(_vVideo.LengthSec > 0 ? _vVideo.LengthSec : p.Duration)}";
            if (_vPlay is not null) _vPlay.Content = _vVideo.Playing ? "\uE769" : "\uE768";
            if (_vVideoBar?.Tag is Slider seek && !seek.IsMouseCaptureWithin && _vVideo.LengthSec > 0) seek.Value = _vVideo.PositionSec / _vVideo.LengthSec;
        }
        else if (p.Kind == MediaKind.Gif && _vGif is not null && _vGif.Frame(GifId(p)) is { } frame) _vStage!.Frame(frame);
    }

    // ---- notes over the picture ----

    private void DrawNotes()
    {
        if (_vNotes is null || _vStage is null) return;
        _vNotes.Children.Clear();
        var p = CurPost;
        if (p is null || !_settings.ViewerNotes || _vNoteList.Count == 0 || p.Width <= 0) return;
        double scale = _vStage.Scale;
        double w = p.Width * scale, h = p.Height * scale;
        double ox = (_vStage.ActualWidth - w) / 2 + _vStage.PanOffset.X, oy = (_vStage.ActualHeight - h) / 2 + _vStage.PanOffset.Y;
        foreach (var n in _vNoteList)
        {
            var box = new Border { Width = Math.Max(8, n.Width * scale), Height = Math.Max(8, n.Height * scale), Background = new SolidColorBrush(Color.FromArgb(0x30, 0xff, 0xff, 0xc0)), BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)), BorderThickness = new Thickness(1) };
            var tip = new ToolTip { Content = new TextBlock { Text = StripHtml(n.Body), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 } };
            box.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(box, 50);
            Canvas.SetLeft(box, ox + n.X * scale); Canvas.SetTop(box, oy + n.Y * scale);
            _vNotes.Children.Add(box);
        }
    }

    private static string StripHtml(string s) => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(s.Replace("<br>", "\n").Replace("<br/>", "\n").Replace("<br />", "\n"), "<[^>]+>", ""));

    // ---- the side panel ----

    private void BuildViewerPanel(Entry e, Post p, List<Comment>? comments, List<Note>? notes, List<PoolInfo>? pools, List<Post>? family, ArtistInfo? artist)
    {
        var s = _vPanel!;
        double keep = _vPanelKey == p.Key ? (_vPanelHost?.Child as ScrollViewer)?.VerticalOffset ?? 0 : 0;
        if (_vPanelKey != p.Key) (_vPanelHost?.Child as ScrollViewer)?.ScrollToTop();
        _vPanelKey = p.Key;
        s.Children.Clear();
        TextBlock Section(string t) { var l = Ui.Label(t); l.Margin = new Thickness(0, 18, 0, 8); s.Children.Add(l); return l; }

        // information first
        Section("Information");
        var info = new Grid();
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        info.ColumnDefinitions.Add(new ColumnDefinition());
        void Info(string k, string? v, UIElement? custom = null)
        {
            if (custom is null && string.IsNullOrWhiteSpace(v)) return;
            int r = info.RowDefinitions.Count;
            info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kt = new TextBlock { Text = k, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 2, 8, 2) };
            Grid.SetRow(kt, r); info.Children.Add(kt);
            var vt = custom ?? new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(vt, r); Grid.SetColumn(vt, 1); info.Children.Add(vt);
        }
        Info("Site", $"{Sites.Name(p.Site)} #{p.Id}");
        Info("Posted", (p.DateIsEstimate ? "about " : "") + Human.Date(p.CreatedUtc.ToLocalTime()));
        Info("Size", p.Width > 0 ? $"{p.Width} × {p.Height} ({p.Megapixels:0.#} MP)" : null);
        Info("File", (p.FileSize > 0 ? Human.Size(p.FileSize) + " · " : "") + p.DownloadExt.ToUpperInvariant() + (p.Ext == "zip" ? " (converted from the ugoira zip)" : ""));
        Info("Rating", p.Rating != Rating.Unknown ? Sites.RatingName(p.Rating) : "Unrated");
        Info("Score", p.Score?.ToString("N0"));
        Info("Favourites", p.FavCount?.ToString("N0"));
        Info("Uploader", p.Uploader);
        Info("Duration", p.Duration > 0 ? Human.Clock(p.Duration) : null);
        Info("Saves as", FileNames.WebName(p));
        if (p.HasSource) Info("Source", null, Link(p.Source, p.Source));
        if (p.ParentId is long par) Info("Parent", $"#{par}");
        if (_marks.Owned(p) is { } own) Info("You have it", own);
        if (e.FromSearches.Count > 0) Info("From", string.Join(", ", e.FromSearches.Select(NameOfSearch)));

        s.Children.Add(info);
        // downloaded? (asks the database, so it's read in the background)
        var dlRow = new TextBlock { Foreground = Ui.R("Ok"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        s.Children.Add(dlRow);
        Task.Run(() => _marks.Downloaded(p)).ContinueWith(t => { if (t.Result is { } path && CurPost == p) { dlRow.Text = "Downloaded: " + path; dlRow.Visibility = Visibility.Visible; } }, TaskScheduler.FromCurrentSynchronizationContext());

        // each site's copy
        if (e.Copies.Count > 1)
        {
            Section("On these sites");
            var row = new WrapPanel();
            for (int k = 0; k < e.Copies.Count; k++)
            {
                var c = e.Copies[k]; int kk = k;
                var b = new Button { Content = $"{Sites.Name(c.Site)} #{c.Id}", Margin = new Thickness(0, 0, 6, 6), ToolTip = "Show this site's copy and its info" };
                if (c == p) b.Style = Ui.S("Primary");
                b.Click += (_, _) => ShowInViewer(_vIndex, kk);
                row.Children.Add(b);
            }
            s.Children.Add(row);
        }

        // tags, side by side
        void TagGroup(string title, IEnumerable<string> tags, TagKind kind)
        {
            var l = tags.Distinct().ToList();
            if (l.Count == 0) return;
            Section(title);
            var wrap = new WrapPanel();
            foreach (var t in l) wrap.Children.Add(TagWord(t, kind));
            s.Children.Add(wrap);
        }
        TagGroup("Artist", p.Artists, TagKind.Artist);
        TagGroup("Copyright", p.Copyrights, TagKind.Copyright);
        TagGroup("Character", p.Characters, TagKind.Character);
        var grouped = p.Artists.Concat(p.Copyrights).Concat(p.Characters).Concat(p.Meta).ToHashSet();
        TagGroup("General", p.Tags.Where(t => !grouped.Contains(t)), TagKind.General);
        TagGroup("Meta", p.Meta, TagKind.Meta);

        // artist
        if (artist is not null)
        {
            Section("Artist (from Danbooru)");
            s.Children.Add(new TextBlock { Text = artist.Name.Replace('_', ' ') + (artist.Group is { } g ? $"  ·  {g}" : ""), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (artist.OtherNames.Length > 0) s.Children.Add(new TextBlock { Text = "Also known as: " + string.Join(", ", artist.OtherNames), Foreground = Ui.R("Sec"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
            foreach (var u in artist.Urls.Take(14)) s.Children.Add(Link(u, u));
        }

        // notes and comments
        if (notes is { Count: > 0 })
        {
            Section($"Notes ({notes.Count})");
            s.Children.Add(Ui.Check("Show notes over the picture (N)", _settings.ViewerNotes, on => { _settings.ViewerNotes = on; _settings.Save(); DrawNotes(); }));
            foreach (var n in notes.Take(30)) s.Children.Add(new TextBlock { Text = "• " + StripHtml(n.Body), TextWrapping = TextWrapping.Wrap, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 2, 0, 2) });
        }
        if (comments is not null)
        {
            Section(comments.Count == 0 ? "Comments: none" : $"Comments ({comments.Count})");
            foreach (var c in comments)
            {
                s.Children.Add(new TextBlock { Text = $"{c.Author} · {c.CreatedUtc.ToLocalTime():d MMM yyyy}" + (c.Score is int sc ? $" · {sc:+0;-0;0}" : ""), Foreground = Ui.R("Faint"), FontSize = Ui.Caption, Margin = new Thickness(0, 6, 0, 0) });
                s.Children.Add(new TextBlock { Text = StripDText(c.Body), TextWrapping = TextWrapping.Wrap });
            }
        }
        else s.Children.Add(Ui.Note("Loading comments, notes and pools…"));

        Section("Keys");
        s.Children.Add(Ui.Note("← → previous / next · ↑ ↓ zoom · 0 fit · 1 actual size · D download · Q queue · V favourite · N notes · H panel · Esc back"));
        if (_vPanelHost?.Child is ScrollViewer sv && keep > 0) sv.ScrollToVerticalOffset(keep);
    }

    /// <summary>One tag in the panel. Click: search it (Back returns here) · middle-click or Ctrl+click: in a new tab ·
    /// Shift+click: add it to this search · right-click: more, including saving it as a tag without leaving.</summary>
    private FrameworkElement TagWord(string t, TagKind kind, bool plain = false)
    {
        var tb = new TextBlock { Text = t.Replace('_', ' '), Foreground = KindBrush(kind), Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = plain ? 12.5 : 13 };
        var b = new Border { Child = tb, Padding = plain ? new Thickness(3, 1, 3, 1) : new Thickness(7, 2, 7, 3), Margin = plain ? new Thickness(0, 0, 4, 1) : new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(plain ? 3 : 5),
            Background = plain ? Brushes.Transparent : Ui.R("Raised"), Cursor = Cursors.Hand,
            ToolTip = "Click: search it · Middle-click or Ctrl+click: in a new tab · Shift+click: add it to this search · Right-click: more" };
        b.MouseEnter += (_, _) => b.Background = Ui.R(plain ? "Raised" : "Raised2");
        b.MouseLeave += (_, _) => b.Background = plain ? Brushes.Transparent : Ui.R("Raised");
        string tag = t;
        b.MouseUp += (_, ev) =>
        {
            if (ev.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
            ev.Handled = true;
            if (ev.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { AddToSearch(tag); return; }
            SearchTag(tag, WantsNewTab(ev));
        };
        b.MouseRightButtonUp += (_, ev) =>
        {
            var m = new ContextMenu();
            void Add(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => a(); m.Items.Add(mi); }
            Add("Search it", () => SearchTag(tag, false));
            Add("Search it in a new tab", () => SearchTag(tag, true));
            Add("Add to this search", () => AddToSearch(tag));
            Add("Exclude from this view", () => { if (_current is { } v) { v.Filters.MustNotHaveTags.Add(tag); UpdateChips(); ApplyView(true); } });
            m.Items.Add(new Separator());
            var saved = _searches.FirstOrDefault(x => x.Queries.Values.SelectMany(q => q).Any(q => TagText.Canonical(q) == TagText.Canonical(tag)));
            if (saved is null) Add("Save as a tag…", () => _ = SaveTagDirect(tag, kind));
            else Add($"Open the saved tag \"{saved.Name}\"", () => OpenSaved(saved));
            Add("Copy", () => { try { Clipboard.SetText(tag); } catch { } });
            m.PlacementTarget = b; m.IsOpen = true; ev.Handled = true;
        };
        return b;
    }

    private void SearchTag(string tag, bool newTab)
    {
        string q = TagText.ToSnake(tag);
        if (!newTab) SearchBox.Text = q;
        RunSearch(q, newTab);
    }

    private void AddToSearch(string tag)
    {
        string base0 = _current?.Draft is { } d && _current.Kind != "favourites" ? DisplayQuery(d) : "";
        SearchBox.Text = (base0 + " " + TagText.ToSnake(tag)).Trim();
        RunSearch(SearchBox.Text);
    }

    /// <summary>Saves a tag from the viewer as a saved tag, without leaving the picture: asks its name, finds it on each site,
    /// then indexes it in the background.</summary>
    private async Task SaveTagDirect(string tag, TagKind kind)
    {
        string snake = TagText.ToSnake(tag);
        if (AskNewSavedTag("The name for this saved tag, and its collections. Then Tsugi finds the same tag on each site and indexes its posts in the background.", tag.Replace('_', ' ')) is not { } ask) return;
        var d = new SavedSearch { Name = ask.name, CreatedUtc = DateTime.UtcNow };
        d.Categories.UnionWith(ask.cats);
        foreach (var s in Sites.All) d.Queries[s] = new() { TagText.ForSite(snake, s) };
        foreach (var off in _settings.DefaultOff) d.Off.Add(off);
        Toast($"Saving \"{d.Name}\": finding it on each site…");
        try
        {
            var m = await _matcher.MatchAllAsync(snake, Site.Danbooru, CancellationToken.None);
            foreach (var (site, match) in m) if (match.Count is > 0 || site == Site.Danbooru) d.Queries[site] = new() { match.Query };
        }
        catch (Exception e) { AppLog.Warn("Matching the new saved tag on each site didn't finish: " + e.Message); }
        _db.SaveSearch(d);
        RefreshSearches();
        _indexer.Enqueue(d.Id, first: true);
        Toast($"Saved \"{d.Name}\". Indexing its posts in the background.");
        if (ViewerOpen && CurPost is { } cp && VEntry is { } ve) BuildViewerPanel(ve, cp, null, null, null, null, null);
    }

    private static string StripDText(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\[/?(quote|b|i|u|s|spoilers?|tn|expand[^\]]*)\]", "").Trim();

    private UIElement Link(string text, string url)
    {
        var tb = new TextBlock { Text = text, Foreground = Ui.R("Accent"), Cursor = Cursors.Hand, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = url };
        tb.MouseLeftButtonUp += (_, _) => OpenPath(url);
        return tb;
    }

    // ---- pools and parent/child sets ----

    /// <summary>The strip under the picture: one tab per set (its parent and children, each pool), the set's pictures in a row.
    /// Clicking one opens that set as a view of its own in the viewer (Back returns here); middle-click opens it in a new tab.</summary>
    private void BuildStrip(Post p, List<PoolInfo> pools, List<Post> family, CancellationToken ct)
    {
        string key = p.Key;
        var keepHere = _current is { Kind: "set" } && _vSets.TryGetValue("here", out var hs) ? hs : default;
        _vSets.Clear();
        if (keepHere.posts is not null) _vSets["here"] = keepHere;
        if (family.Count > 0 && (keepHere.posts is null || !family.All(f => keepHere.posts.Any(x => x.Key == f.Key))))
        {
            var all = family.Append(p).GroupBy(x => x.Key).Select(g => g.First()).OrderBy(x => x.ParentId.HasValue ? 1 : 0).ThenBy(x => x.Id).ToList();
            _vSets["family"] = ($"Parent and children ({all.Count})", all);
        }
        if (_vSets.Count == 0 && pools.Count == 0) { HideStrip(); return; }
        // only pools: the strip that's showing stays until they arrive (no flicker between pictures of the same set)
        if (_vSets.Count > 0) ShowStripTabs(p);
        foreach (var pool in pools)
        {
            var pl = pool;
            _ = Task.Run(async () =>
            {
                // the pool's posts, in the pool's order (the first 100 here)
                var ids = pl.PostIds.Take(100).ToList();
                var posts = new List<Post>();
                try
                {
                    var page = await _sites[pl.Site].SearchAsync($"pool:{pl.Id}", null, ct);
                    var byId = page.Posts.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
                    posts = ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
                    if (posts.Count == 0) posts = page.Posts.Take(100).ToList();
                }
                catch { }
                if (posts.Count == 0) return;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (ct.IsCancellationRequested || CurPost?.Key != key) return;
                    _vSets["pool" + pl.Id] = ($"Pool: {pl.Name.Replace('_', ' ')} ({pl.PostIds.Length})", posts);
                    ShowStripTabs(p);
                });
            }, ct);
        }
    }

    private void HideStrip()
    {
        if (_vStripHost is null) return;
        _vStripHost.Visibility = Visibility.Collapsed;
        _vStripSplit!.Visibility = Visibility.Collapsed;
        _vStripColDef!.Width = new GridLength(0);
        _vStripKey = "";
    }

    private void ShowStripTabs(Post p)
    {
        if (_vSets.Count == 0 || _vStripOff) { HideStrip(); return; }
        _vStripHost!.Visibility = Visibility.Visible;
        _vStripSplit!.Visibility = Visibility.Visible;
        _vStripColDef!.Width = new GridLength(Math.Clamp(_settings.StripHeight, 120, 600));
        if (!_vSets.ContainsKey(_vStripTab)) _vStripTab = _vSets.Keys.First();
        _vStripTabs!.Children.Clear();
        // one set to a line, its whole name shown (wrapping if it's long)
        double textW = Math.Max(80, (_vStripColDef.Width.Value) - 30);
        foreach (var (k, (label, _)) in _vSets)
        {
            var rb = new RadioButton { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = textW }, Style = Ui.S("Tab"), GroupName = "vstrip", IsChecked = k == _vStripTab, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = label };
            string kk = k;
            rb.Checked += (_, _) => { _vStripTab = kk; FillStrip(p); };
            _vStripTabs.Children.Add(rb);
        }
        var dl = new Button { Style = Ui.S("Link"), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "\uE896", FontFamily = Ui.Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) }, new TextBlock { Text = "Download this set…", FontSize = 12.5 } } }, ToolTip = "Download the set showing here, in its order (numbered 001, 002… so the files sort that way)" };
        dl.Click += (_, _) => DownloadSetMenu(dl);
        _vStripTabs.Children.Add(dl);
        FillStrip(p);
    }

    /// <summary>The set's name for its queue: the pool's own name, or "Danbooru 123 parent and children".</summary>
    private string SetQueueName(string tab, string label)
    {
        string n = System.Text.RegularExpressions.Regex.Replace(label, @"\s*\(\d[\d,]*\)\s*$", "");
        if (n.StartsWith("Pool: ")) return n[6..].Trim();
        var first = _vSets.TryGetValue(tab, out var set) && set.posts.Count > 0 ? set.posts[0] : CurPost;
        return first is null ? n : $"{Sites.Name(first.Site)} {first.Id} {n.ToLowerInvariant()}";
    }

    /// <summary>Download now, or add to the queue named after the set; either way in the set's order, numbered.</summary>
    private void DownloadSetMenu(FrameworkElement anchor)
    {
        if (!_vSets.TryGetValue(_vStripTab, out var set) || set.posts.Count == 0) return;
        string qname = SetQueueName(_vStripTab, set.label);
        var posts = set.posts.ToList();
        var menu = new ContextMenu();
        void Add(string head, Action a) { var mi = new MenuItem { Header = head }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Add($"Download all {posts.Count:N0} now, in order", () => QueueSet(qname, posts, start: true));
        Add($"Add to the queue “{qname}” (download later)", () => QueueSet(qname, posts, start: false));
        menu.PlacementTarget = anchor; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }

    private void QueueSet(string qname, List<Post> posts, bool start)
    {
        long id = _db.QueueNamed(qname);
        int added = _db.AddToQueue(id, posts, numbered: true);
        if (start) { _downloader.Parallel = _settings.ParallelDownloads; _downloader.Start(new[] { id }); }
        if (_settings.FavouriteOnSave && !_settings.NoFavouriteQueues.Contains(id)) FavouriteQuietly(posts);
        Remember(new HistoryEntry { Kind = HistoryKind.Queued, Title = $"{added:N0} added to {qname}", Detail = qname, Key = "q" + id + ":" + DateTime.UtcNow.Ticks });
        RefreshQueuesSoon();
        Toast(added == 0 ? $"They're all in “{qname}” already." : start ? $"Downloading {added:N0} into “{qname}”, in order (001, 002…). Progress is in the bar at the bottom." : $"Added {added:N0} to “{qname}”, in order. Download it from Queues.");
    }

    private void FillStrip(Post p)
    {
        if (!_vSets.TryGetValue(_vStripTab, out var set)) return;
        string stripKey = _vStripTab + "|" + string.Join(",", set.posts.Select(x => x.Key));
        if (stripKey == _vStripKey) { MarkStrip(p); return; }
        _vStripKey = stripKey;
        _vStripRow!.Children.Clear();
        var posts = set.posts;
        string title = set.label;
        foreach (var x in posts)
        {
            // the picture fills the strip's width at its own shape (very tall ones are trimmed rather than shrunk)
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top };
            var frame = new Border { Child = img, Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Cursor = Cursors.Hand, Tag = x.Key, ToolTip = $"{Sites.Name(x.Site)} #{x.Id}\nClick: open · Middle-click or Ctrl+click: in a new tab", Background = Ui.R("Raised"), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Stretch };
            var px = x;
            _ = Task.Run(async () =>
            {
                try
                {
                    var f = await _previews.GetAsync(px, CancellationToken.None);
                    var bmp = f is null ? null : Thumbs.Decode(f, 320);
                    if (bmp is not null) _ = Dispatcher.BeginInvoke(() => { img.Source = bmp; frame.Background = Brushes.Transparent; });
                }
                catch { }
            });
            frame.MouseUp += (_, e) =>
            {
                if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
                e.Handled = true;
                bool nt = WantsNewTab(e);
                // already in this set's view: just move to it
                if (!nt && _current is { Kind: "set" } cv && cv.Title == title && View.Items.ToList().FindIndex(en => en.Copies.Any(c => c.Key == px.Key)) is int at and >= 0) { ShowInViewer(at); return; }
                OpenPostsInViewer(posts, px, title, nt);
            };
            _vStripRow.Children.Add(frame);
        }
        FitStripPictures();
        MarkStrip(p);
    }

    /// <summary>Outlines this picture in the strip and brings it into view.</summary>
    private void MarkStrip(Post p)
    {
        if (_vStripRow is null) return;
        foreach (var f in _vStripRow.Children.OfType<Border>())
        {
            bool on = f.Tag as string == p.Key || VEntry?.Copies.Any(c => c.Key == f.Tag as string) == true;
            f.BorderBrush = on ? Ui.R("Accent") : Brushes.Transparent;
            if (on) f.BringIntoView();
        }
    }

    private void FitStripPictures()
    {
        if (_vStripRow is null || _vStripHost is null) return;
        // each picture fills the strip's width; its height follows its shape (from the post's size until the picture arrives)
        double w = _vStripRow.ActualWidth > 20 ? _vStripRow.ActualWidth : Math.Max(60, (_vStripColDef?.ActualWidth ?? _settings.StripHeight) - 20);
        if (_vStripTabs is not null && _vStripColDef is not null)
            foreach (var rb in _vStripTabs.Children.OfType<RadioButton>()) if (rb.Content is TextBlock tb) tb.MaxWidth = Math.Max(80, _vStripColDef.ActualWidth - 30);
        if (!_vSets.TryGetValue(_vStripTab, out var set)) return;
        foreach (var f in _vStripRow.Children.OfType<Border>())
        {
            var post = set.posts.FirstOrDefault(x => x.Key == f.Tag as string);
            double aspect = post is { Width: > 0, Height: > 0 } ? (double)post.Height / post.Width : 1.3;
            double h = Math.Clamp((w - 4) * aspect, 40, (w - 4) * 1.6) + 4;
            f.Height = h;
        }
    }

    // ---- keys in the viewer ----

    private bool ViewerKey(Key key, ModifierKeys mods)
    {
        if (!ViewerOpen) return false;
        var p = CurPost;
        bool video = p?.Kind == MediaKind.Video && _vVideo is not null;
        switch (key)
        {
            case Key.Escape: CloseViewer(); return true;
            case Key.Back: if (_tab.Back.Count > 0) GoBack(); else CloseViewer(); return true;
            case Key.Right: case Key.PageDown:
                if (video && mods.HasFlag(ModifierKeys.Shift)) { _vVideo!.Seek(Math.Min(_vVideo.LengthSec, _vVideo.PositionSec + 5)); return true; }
                if (_vIndex < View.Items.Count - 1) ShowInViewer(_vIndex + 1); return true;
            case Key.Left: case Key.PageUp:
                if (video && mods.HasFlag(ModifierKeys.Shift)) { _vVideo!.Seek(Math.Max(0, _vVideo.PositionSec - 5)); return true; }
                if (_vIndex > 0) ShowInViewer(_vIndex - 1); return true;
            case Key.Home: ShowInViewer(0); return true;
            case Key.End: ShowInViewer(View.Items.Count - 1); return true;
            case Key.Up: if (video) { _vVideo!.Volume = Math.Min(100, _vVideo.Volume + 5); _settings.Volume = _vVideo.Volume; } else _vStage!.ZoomBy(1.15); return true;
            case Key.Down: if (video) { _vVideo!.Volume = Math.Max(0, _vVideo.Volume - 5); _settings.Volume = _vVideo.Volume; } else _vStage!.ZoomBy(1 / 1.15); return true;
            case Key.OemPlus: case Key.Add: _vStage!.ZoomBy(1.15); return true;
            case Key.OemMinus: case Key.Subtract: _vStage!.ZoomBy(1 / 1.15); return true;
            case Key.D0: case Key.NumPad0: _vStage!.Fit(); return true;
            case Key.D1: case Key.NumPad1: _vStage!.Actual(); return true;
            case Key.Space: if (video) _vVideo!.TogglePause(); return true;
            case Key.D: if (VEntry is { } e1) _ = SaveAs(e1.Best); return true;
            case Key.Q: if (VEntry is { } e2) AddToQueue(new() { e2.Best }); return true;
            case Key.V: if (VEntry is { } e3) Favourite(new() { e3 }).ContinueWith(_ => UpdateViewerMarks(), TaskScheduler.FromCurrentSynchronizationContext()); return true;
            case Key.N: _settings.ViewerNotes = !_settings.ViewerNotes; _settings.Save(); DrawNotes(); return true;
            case Key.H: ToggleViewerPanel(); return true;
            case Key.P when mods == ModifierKeys.None: ToggleStrip(); return true;
        }
        return false;
    }
}
