using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;
using Tsugi.Data.Boorus;

namespace Tsugi.App;

/// <summary>
/// The window: title bar, rail, the screens (Browse, Queues, Import, Settings, Look), the status bar, the log and the keys popup.
/// Owns the shared parts: settings, database, sign-ins, site modules, the index, downloads, the owned-files scan and backups.
/// </summary>
public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Db _db;
    private readonly AccountStore _accounts;
    private readonly SiteClients _sites;
    private readonly Indexer _indexer;
    private readonly Downloader _downloader;
    private readonly OwnedScan _ownedScan;
    private readonly Backups _backups;
    private readonly PreviewCache _previews;
    private readonly Thumbs _thumbs;
    private readonly TagMatcher _matcher;
    private readonly Marks _marks;
    private readonly DispatcherTimer _statusTimer;
    private string _screen = "Browse";

    public MainWindow()
    {
        InitializeComponent();
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/tsugi.png")); } catch { }
        _settings = AppSettings.Load();
        _settings.UncleanExits++;
        _settings.Save();
        Net.Version = AppUpdates.Real;
        _db = new Db(AppPaths.Database);
        _accounts = new AccountStore(AppPaths.AccountsFile);
        _sites = new SiteClients(_accounts);
        GelbooruClient.Remember(_db.TagKinds(Site.Gelbooru));
        ZerochanDates.Learn(_db.ZerochanDatesKnown());
        _marks = new Marks(_db);
        _indexer = new Indexer(_db, _sites) { LiveOnlyAbove = _settings.LiveOnlyAbove };
        _downloader = new Downloader(_db, _sites, _marks) { Parallel = _settings.ParallelDownloads, UserFor = s => _accounts[s].User };
        _ownedScan = new OwnedScan(_db);
        _backups = new Backups(_db, _sites, _accounts, _settings.BackupsDir);
        _previews = new PreviewCache(_settings.CacheDir);
        _thumbs = new Thumbs(_previews, Dispatcher);
        _matcher = new TagMatcher(_sites);
        _thumbs.Arrived += () => View.InvalidateVisual();

        _indexer.SiteUsable = s => s switch
        {
            Site.Gelbooru => _accounts[s].Key.Length > 0 && _accounts[s].UserId.Length > 0,
            Site.Zerochan => _accounts[s].User.Length > 0,
            _ => true,
        };
        _indexer.FirstFound += posts => _marks.MarkSeen(Blend.Merge(posts));
        _indexer.Finished += job => Dispatcher.BeginInvoke(() => IndexFinished(job));
        _indexer.Changed += () => Dispatcher.BeginInvoke(RefreshSideSoon);
        _downloader.ItemChanged += (_, _) => Dispatcher.BeginInvoke(() => { _marks.Refresh(); QueueItemChanged(); });
        _downloader.Finished += s => Dispatcher.BeginInvoke(() => { _lastResult = s; Toast(s); _marks.Refresh(); View.InvalidateVisual(); RefreshQueuesSoon(); });
        _ownedScan.Finished += s => Dispatcher.BeginInvoke(() => { _lastResult = s; Toast(s); _marks.Refresh(); View.InvalidateVisual(); if (_screen == "Settings") ShowSettings(); });

        SetUpGrid();
        BuildRail();
        AppLog.Added += line => Dispatcher.BeginInvoke(() => { if (LogDrawer.Visibility == Visibility.Visible) AppendLog(line); if (line.Level == AppLog.Level.Error) ShowLog(); });

        RestoreWindow();
        _statusTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => UpdateStatus(), Dispatcher);
        _statusTimer.Start();
        BuildKeys();
        SizeChanged += (_, _) => { if (KeysOpen) { KeysLayer.Visibility = Visibility.Collapsed; ToggleKeys(); } };
        VersionText.Text = App.Version;
        Loaded += (_, _) =>
        {
            OnStateChanged(null, EventArgs.Empty);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => OnStateChanged(null, EventArgs.Empty));
            StartBrowse();
            if (!App.SelfTest) { StartUpdateChecks(); StartBackgroundWork(); }
        };
        SourceInitialized += (_, _) => OnStateChanged(null, EventArgs.Empty);
        LocationChanged += (_, _) => { if (WindowState == WindowState.Maximized) OnStateChanged(null, EventArgs.Empty); };
    }

    /// <summary>At start: check every saved tag for new posts (and say how many), look for new files you have, back up.</summary>
    private void StartBackgroundWork()
    {
        if (_settings.CheckOnStart)
        {
            _startCheck = true;
            _startNew = 0;
            _indexer.CheckAll(_searches, TimeSpan.FromDays(Math.Max(1, _settings.FullRefreshDays)));
        }
        if (_db.OwnedDirs().Count > 0) _ownedScan.Start();
        if (_settings.AutoBackup)
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMinutes(1));
                bool accounts = _settings.BackupAccounts && (_settings.LastAccountBackup is null || DateTime.UtcNow - _settings.LastAccountBackup > TimeSpan.FromDays(1));
                try
                {
                    await _backups.MakeAsync(accounts, App.Version, CancellationToken.None);
                    if (accounts) Dispatcher.Invoke(() => { _settings.LastAccountBackup = DateTime.UtcNow; _settings.Save(); });
                }
                catch (Exception e) { AppLog.Warn("The automatic backup didn't finish: " + e.Message); }
            });
    }

    private bool _startCheck;
    private int _startNew;


    private readonly DispatcherTimer _indexReload = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly HashSet<long> _indexedSince = new();

    private void IndexFinished(IndexJob job)
    {
        foreach (var p in job.Problems) AppLog.Warn($"{job.Name}: {p}");
        _marks.Flush();
        // the view and the list catch up a few seconds later, once for many finished tags (indexing hundreds at once stays smooth)
        _indexedSince.Add(job.Search);
        _indexReload.Tick -= IndexReloadTick; _indexReload.Tick += IndexReloadTick;
        if (!_indexReload.IsEnabled) _indexReload.Start();
        if (_startCheck && _indexer.Current is null && _indexer.Waiting == 0)
        {
            _startCheck = false;
            Task.Run(() => _db.NewCounts()).ContinueWith(t =>
            {
                if (t.Exception is not null) return;
                var counts = t.Result;
                int tags = counts.Count(kv => kv.Value > 0), total = counts.Values.Sum();
                string msg = total == 0 ? "Checked your saved tags: nothing new since you last looked." : $"Checked your saved tags: {total:N0} new {(total == 1 ? "post" : "posts")} across {tags} {(tags == 1 ? "tag" : "tags")}.";
                _lastResult = msg;
                Toast(msg);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void IndexReloadTick(object? s, EventArgs e)
    {
        _indexReload.Stop();
        var done = _indexedSince.ToList(); _indexedSince.Clear();
        _searches = _db.Searches();
        RefreshSideSoon();
        if (_current is { } c && done.Any(id => c.SearchIds.Contains(id)) && !ViewerOpen) Reload(keepPosition: true);
    }

    // ---- the rail and the screens ----

    private readonly Dictionary<string, (RadioButton btn, TextBlock? badge)> _railItems = new();

    /// <summary>The menu along the top: words, the chosen one underlined in the accent; Queues shows how many are waiting.</summary>
    private void BuildRail()
    {
        NavBar.Children.Clear(); _railItems.Clear();
        void Add(string id, string label, string tip)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var badge = new TextBlock { Foreground = Ui.R("Accent"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
            var content = new StackPanel { Orientation = Orientation.Horizontal }; content.Children.Add(text); content.Children.Add(badge);
            var b = new RadioButton { Content = content, Style = Ui.S("Tab"), GroupName = "nav", ToolTip = tip };
            b.Click += (_, _) => ShowScreen(id);
            NavBar.Children.Add(b);
            _railItems[id] = (b, badge);
        }
        Add("Browse", "Browse", "Search and your saved tags");
        Add("Queues", "Queues", "Download queues");
        Add("Import", "Import", "Import searches: Danbooru saved searches, Firefox bookmarks, Boorusama");
        Add("Look", "Look", "Look: themes, colours, fonts and shape");
        Add("Settings", "Settings", "Settings (S)");
        NavBar.Visibility = _settings.RailHidden ? Visibility.Collapsed : Visibility.Visible;
        MarkRail();
        Looks.Changed += ApplyLookExtras;
        ApplyLookExtras();
    }

    /// <summary>Bits of the look that brushes alone don't reach.</summary>
    private void ApplyLookExtras()
    {
        var acc = ((SolidColorBrush)Ui.R("Accent")).Color;
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        g.GradientStops.Add(new GradientStop(acc, 0)); g.GradientStops.Add(new GradientStop(Color.FromArgb(0, acc.R, acc.G, acc.B), 0.75));
        SideDivider.Background = g;
        CollectionsLabel.Text = Ui.Spaced("Collections"); SavedLabel.Text = Ui.Spaced("Saved tags");
        foreach (var (_, (_, badge)) in _railItems) if (badge is not null) badge.Foreground = Ui.R("Accent");
        // rows built in code hold the old brushes: build them again
        if (IsLoaded) { BuildSide(); BuildSiteStrip(); }
    }

    private void OnKeysButton(object s, RoutedEventArgs e) => ToggleKeys();

    private void MarkRail()
    {
        foreach (var (id, (b, _)) in _railItems) b.IsChecked = id == _screen;
    }

    private void SetRailBadge(string id, int n)
    {
        if (!_railItems.TryGetValue(id, out var item) || item.badge is null) return;
        item.badge.Text = n > 999 ? "999+" : n.ToString("N0");
        item.badge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowScreen(string id)
    {
        if (ViewerOpen) CloseViewer();
        _screen = id;
        ScreenText.Text = id;
        MarkRail();
        bool browse = id == "Browse";
        BrowsePage.Visibility = browse ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Visibility = browse ? Visibility.Collapsed : Visibility.Visible;
        switch (id)
        {
            case "Browse": PageHost.Content = null; View.Focus(); break;
            case "Queues": ShowQueues(); break;
            case "Import": ShowImport(); break;
            case "Settings": ShowSettings(); break;
            case "Look": OpenLook(); break;
        }
    }

    /// <summary>Puts a screen built in code into the page area, under a header line (DESIGN.md: title, then what it does).</summary>
    private void ShowPage(string title, string what, UIElement content)
    {
        var dock = new DockPanel { Margin = new Thickness(0) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 20, 28, 14) };
        var t = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Bottom };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "HeadFont"); t.SetResourceReference(TextBlock.FontSizeProperty, "PageTitleSize");
        head.Children.Add(t);
        head.Children.Add(new TextBlock { Text = what, Foreground = Ui.R("Sec"), Margin = new Thickness(14, 0, 0, 7), VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        dock.Children.Add(content);
        PageHost.Content = dock;
    }

    /// <summary>For the Look screen (shared with the other apps' code).</summary>
    private void ShowSettingsWindow(string title, UIElement content) => ShowPage(title, "Colours, font, shape and spacing. Everything applies as you change it.", content);

    // ---- window ----

    private void RestoreWindow()
    {
        double sw = SystemParameters.WorkArea.Width, sh = SystemParameters.WorkArea.Height;
        double w = Math.Max(MinWidth, _settings.WinWidth), h = Math.Max(MinHeight, _settings.WinHeight);
        bool tooBig = w > sw || h > sh;
        if (tooBig) { w = Math.Max(MinWidth, sw * 0.85); h = Math.Max(MinHeight, sh * 0.85); }
        Width = w; Height = h;
        if (!tooBig && _settings.WinLeft is double left && _settings.WinTop is double top && !double.IsNaN(left) && !double.IsNaN(top))
        {
            var r = new Rect(left, top, w, h);
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.Contains(r)) { WindowStartupLocation = WindowStartupLocation.Manual; Left = left; Top = top; }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (_settings.WinMax || tooBig) WindowState = WindowState.Maximized;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        bool max = WindowState == WindowState.Maximized && !_fullScreen;
        Frame.Margin = max ? Overhang() : new Thickness(0);
        Chrome.ResizeBorderThickness = max || _fullScreen ? new Thickness(0) : new Thickness(6);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT Monitor, Work; public uint Flags; }

    /// <summary>How far the maximised window reaches past the screen's work area on each side (measured, not guessed).</summary>
    private Thickness Overhang()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var w)) return new Thickness(7);
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return new Thickness(7);
            var dpi = VisualTreeHelper.GetDpi(this);
            return new Thickness(Math.Max(0, mi.Work.L - w.L) / dpi.DpiScaleX, Math.Max(0, mi.Work.T - w.T) / dpi.DpiScaleY, Math.Max(0, w.R - mi.Work.R) / dpi.DpiScaleX, Math.Max(0, w.B - mi.Work.B) / dpi.DpiScaleY);
        }
        catch { return new Thickness(7); }
    }

    private void OnMinimize(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object s, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_fullScreen)
        {
            _settings.WinMax = WindowState == WindowState.Maximized;
            var b = RestoreBounds;
            if (!b.IsEmpty && WindowState != WindowState.Maximized) { _settings.WinLeft = b.Left; _settings.WinTop = b.Top; _settings.WinWidth = b.Width; _settings.WinHeight = b.Height; }
        }
        _settings.UncleanExits = 0;
        _settings.Save();
        FlushSeen();
        InstallOnQuitIfWanted();
        _indexer.Stop(); _downloader.Stop(); _ownedScan.Stop();
        try { _vVideo?.Dispose(); AudioDevice.Stop(); } catch { }
        AppLog.Info("Tsugi closed.");
    }

    private bool _fullScreen;
    private WindowState _beforeFull;

    private void ToggleFullScreen()
    {
        _fullScreen = !_fullScreen;
        if (_fullScreen)
        {
            _beforeFull = WindowState;
            TitleBar.Visibility = Visibility.Collapsed;
            Chrome.CaptionHeight = 0;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            Frame.Margin = new Thickness(0);
        }
        else
        {
            TitleBar.Visibility = Visibility.Visible;
            Chrome.CaptionHeight = 64;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _beforeFull;
        }
        OnStateChanged(null, EventArgs.Empty);
    }

    private bool _panelsHidden;
    private void TogglePanels()
    {
        if (ViewerOpen) { ToggleViewerPanel(); return; }
        _panelsHidden = !_panelsHidden;
        var v = _panelsHidden ? Visibility.Collapsed : Visibility.Visible;
        ResultsHead.Visibility = v; TitleBar.Visibility = v; StatusBar.Visibility = v;
        if (_panelsHidden) { SideCol.Width = new GridLength(0); Side.Visibility = Visibility.Collapsed; SideSplit.Visibility = Visibility.Collapsed; }
        else ApplySidebar();
    }

    private void ToggleRail()
    {
        _settings.RailHidden = !_settings.RailHidden; _settings.Save();
        NavBar.Visibility = _settings.RailHidden ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ToggleSidebar() { _settings.SidebarHidden = !_settings.SidebarHidden; _settings.Save(); ApplySidebar(); }

    private void ApplySidebar()
    {
        bool hide = _settings.SidebarHidden;
        Side.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SideSplit.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        SideCol.Width = hide ? new GridLength(0) : new GridLength(Math.Clamp(_settings.SidebarWidth, 200, 480));
    }

    private void OnSideDragged(object s, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _settings.SidebarWidth = Math.Clamp(SideCol.ActualWidth, 200, 480);
        SideCol.Width = new GridLength(_settings.SidebarWidth);
        _settings.Save();
    }
}
