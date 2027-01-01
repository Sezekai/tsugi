using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>The status bar, the title bar's pills, toasts, the log drawer, the keys popup and the keyboard.</summary>
public partial class MainWindow
{
    private string? _lastResult;
    private JobProgress? _opJob;
    private ActiveFile? _opFile;

    /// <summary>The job the status bar shows: an update, a one-off job, downloads, indexing, the owned-files scan or a backup.</summary>
    private (JobProgress job, string kind)? CurrentJob()
    {
        if (_updateJob is { Finished: false } u) return (u, "update");
        if (_opJob is { Finished: false } o) return (o, "op");
        if (_downloader.Running && _downloader.Progress is { } d) return (d, "download");
        if (_indexer.Current?.Progress is { Finished: false } i) return (i, "index");
        if (_ownedScan.Running && _ownedScan.Progress is { } s) return (s, "owned");
        if (_backups.Progress is { Finished: false } b) return (b, "backup");
        return null;
    }

    private void UpdateStatus()
    {
        if (_current?.Feed is not null) UpdateCount();
        var cur = CurrentJob();
        UpdatePills();
        if (cur is null)
        {
            JobName.Text = _lastResult is null ? "Ready" : "Done";
            JobDetail.Text = _lastResult ?? "Nothing running";
            JobBar.Visibility = Visibility.Collapsed; JobPct.Text = ""; JobTimes.Text = "";
            StopBtn.Visibility = PauseBtn.Visibility = Visibility.Collapsed;
            QueueText.Text = "";
            return;
        }
        var (job, kind) = cur.Value;
        JobName.Text = job.Name;
        JobBar.Visibility = Visibility.Visible;
        bool known = job.SizeKnown;
        JobBar.IsIndeterminate = !known;
        JobBar.Value = job.Fraction;
        string pct = known ? $"{job.Fraction * 100:0}%  ·  {job.Done:N0} of {job.Total:N0}" : "size not known yet";
        string detail = job.Current;
        if (kind == "download")
        {
            double speed = _downloader.Speed;
            var active = _downloader.Active;
            long got = active.Sum(a => Interlocked.Read(ref a.Bytes)), all = active.Sum(a => a.Total);
            detail = active.Count == 0 ? "Starting…" : string.Join(" · ", active.Select(a => a.Name).Take(2)) + (active.Count > 2 ? $" +{active.Count - 2}" : "");
            pct += $"  ·  {Human.Size(_downloader.BytesDone)}" + (all > 0 ? $" (now {Human.Size(got)} of {Human.Size(all)})" : "") + (speed > 0 ? $" · {Human.Size((long)speed)}/s" : "");
            pct += $"  ·  {_downloader.Downloaded:N0} done, {_downloader.Skipped:N0} skipped" + (_downloader.Failed > 0 ? $", {_downloader.Failed:N0} failed" : "");
        }
        else if (kind == "update") pct = UpdateAmounts();
        else if (kind == "op" && _opFile is { } f && f.Total > 0) { JobBar.IsIndeterminate = false; JobBar.Value = Math.Min(0.99, f.Bytes / (double)f.Total); pct = $"{JobBar.Value * 100:0}%  ·  {Human.Size(f.Bytes)} of {Human.Size(f.Total)}"; }
        JobDetail.Text = detail;
        JobPct.Text = pct;
        string times = $"{Human.Clock(job.Elapsed)} elapsed · " + (kind == "update" ? UpdateLeft() : known ? Human.Left(job.SecondsLeft) : "working out time left…");
        if (job.Stalled)
        {
            times = $"Nothing new for {Human.Clock(job.StalledFor)} · the log (L) shows what's running · " + times;
            JobTimes.Foreground = Ui.R("Warn");
        }
        else JobTimes.Foreground = Ui.R("Sec");
        if (kind == "index" && _indexer.Paused) times = "Paused · " + times;
        JobTimes.Text = times;
        StopBtn.Visibility = Visibility.Visible;
        PauseBtn.Visibility = kind == "index" ? Visibility.Visible : Visibility.Collapsed;
        PauseBtn.Content = _indexer.Paused ? "Resume" : "Pause";
        QueueText.Text = kind == "index" && _indexer.Waiting > 0 ? $"{_indexer.Waiting:N0} more saved tags queued" : kind == "download" && _downloader.Queues.Count > 1 ? $"{_downloader.Queues.Count} queues running" : "";
    }

    /// <summary>One pill per kind of background work, so it's visible on every screen.</summary>
    private int _pillTicks;
    private bool _pillCounting;

    private void UpdatePills()
    {
        // progress shows in the status bar at the bottom only; the top keeps just the queues' waiting count
        if (Pills.Children.Count > 0) Pills.Children.Clear();
        Pills.Visibility = Visibility.Collapsed;
        if (++_pillTicks % 10 == 1 && !_pillCounting)
        {
            _pillCounting = true;
            Task.Run(() => _db.Queues().Sum(q => Math.Max(0, q.Count - q.Done - q.Skipped))).ContinueWith(t => { _pillCounting = false; if (t.Exception is null) SetRailBadge("Queues", t.Result); }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private Border MakePill()
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Ui.R("Accent"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new ProgressBar { Width = 46, Height = 4, Margin = new Thickness(8, 0, 6, 0), Maximum = 1, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { FontSize = 12, Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Child = sp, Background = Ui.R("Raised"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Height = 22, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 8, 1), Cursor = Cursors.Hand };
        b.MouseLeftButtonUp += (_, _) => { if (b.Tag as string == "download") ShowScreen("Queues"); else ShowLog(); };
        return b;
    }

    private void OnStopJob(object s, RoutedEventArgs e)
    {
        switch (CurrentJob()?.kind)
        {
            case "update": StopUpdate(); break;
            case "download": _downloader.Stop(); break;
            case "index": _indexer.Stop(); break;
            case "owned": _ownedScan.Stop(); break;
            case "op": _current?.Cts.Cancel(); break;
        }
    }

    private void OnPauseJob(object s, RoutedEventArgs e) { if (_indexer.Paused) _indexer.Resume(); else _indexer.Pause(); UpdateStatus(); }

    // ---- toasts ----

    private void Toast(string text, bool error = false)
    {
        var icon = new TextBlock { Text = error ? "\uE783" : "\uE73E", FontFamily = Ui.Icons, Foreground = Ui.R(error ? "Danger" : "Ok"), Margin = new Thickness(0, 1, 10, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        var card = new Border
        {
            Child = row, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 14, 9), Margin = new Thickness(0, 8, 0, 0),
        };
        Toasts.Children.Add(card);
        while (Toasts.Children.Count > 4) Toasts.Children.RemoveAt(0);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 7 : 5) };
        timer.Tick += (_, _) => { timer.Stop(); Toasts.Children.Remove(card); };
        timer.Start();
        if (error) AppLog.Warn(text);
    }

    // ---- the log drawer ----

    // The log drawer: a list that lays out only the lines on screen. New lines arrive in batches (a few times a second), and
    // it only follows the end while you're at the end, so reading further up isn't pulled away.
    private readonly System.Collections.ObjectModel.ObservableCollection<AppLog.Line> _logLines = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<AppLog.Line> _logPending = new();
    private DispatcherTimer? _logTimer;
    private const int LogShown = 5000;
    private volatile bool _logOpen;

    private void ToggleLog() { if (LogDrawer.Visibility == Visibility.Visible) HideLog(); else ShowLog(); }
    private void ShowLog()
    {
        if (LogDrawer.Visibility == Visibility.Visible) return;
        if (LogList.ItemsSource is null)
        {
            LogList.ItemsSource = _logLines;
            LogList.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) => CopyLogLines(), (_, e) => e.CanExecute = LogList.SelectedItems.Count > 0));
        }
        while (_logPending.TryDequeue(out _)) { }
        _logOpen = true;
        _logLines.Clear();
        foreach (var l in AppLog.All.TakeLast(LogShown)) _logLines.Add(l);
        LogDrawer.Visibility = Visibility.Visible;
        _logTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => FlushLog(), Dispatcher);
        _logTimer.Start();
        LogToEnd();
    }
    private void HideLog() { _logOpen = false; LogDrawer.Visibility = Visibility.Collapsed; _logTimer?.Stop(); _logLines.Clear(); while (_logPending.TryDequeue(out _)) { } View.Focus(); }
    /// <summary>Called from any thread for each new log line: only queued (the drawer picks them up a few times a second).</summary>
    private void QueueLogLine(AppLog.Line line) { if (_logOpen) _logPending.Enqueue(line); }
    private void FlushLog()
    {
        if (_logPending.IsEmpty) return;
        var sv = LogScroller;
        bool atEnd = sv is null || sv.VerticalOffset >= sv.ScrollableHeight - 1;
        var recent = _logLines.Skip(Math.Max(0, _logLines.Count - 200)).ToHashSet();
        while (_logPending.TryDequeue(out var l)) if (!recent.Contains(l)) _logLines.Add(l);
        while (_logLines.Count > LogShown) _logLines.RemoveAt(0);
        if (atEnd) LogToEnd();
    }
    private ScrollViewer? LogScroller => LogList.Template?.FindName("ScrollViewer", LogList) as ScrollViewer ?? FindChild<ScrollViewer>(LogList);
    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(d); i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }
    private void LogToEnd() { if (_logLines.Count > 0) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_logLines.Count > 0) LogList.ScrollIntoView(_logLines[^1]); }); }
    private void CopyLogLines()
    {
        var picked = LogList.SelectedItems.Cast<AppLog.Line>().OrderBy(l => _logLines.IndexOf(l)).Select(l => l.ToString());
        try { Clipboard.SetText(string.Join(Environment.NewLine, picked)); } catch { }
    }
    private void OnLogButton(object s, RoutedEventArgs e) => ToggleLog();
    private void OnLogClear(object s, RoutedEventArgs e) { AppLog.Clear(); _logLines.Clear(); while (_logPending.TryDequeue(out _)) { } }
    private void OnLogCopy(object s, RoutedEventArgs e) { try { Clipboard.SetText(string.Join(Environment.NewLine, AppLog.All.Select(l => l.ToString()))); Toast("The log is on the clipboard."); } catch { } }
    private void OnLogsFolder(object s, RoutedEventArgs e) { Directory.CreateDirectory(AppPaths.Logs); OpenPath(AppPaths.Logs); }

    private static void OpenPath(string p) { try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch { } }

    // ---- keyboard ----

    private static readonly (string group, (string keys, string does)[] rows)[] KeyList =
    {
        ("Anywhere", new[]
        {
            ("K", "Open or close this list"), ("/  ·  Ctrl+F", "Search (the search box)"), ("↑ ↓  ·  Enter", "Choose a suggestion"), ("F  ·  F11", "Full screen"), ("H", "Hide the bars (in the viewer: its panel)"),
            ("L", "Open or close the log"), ("M", "Show or hide the menu"), ("B", "Show or hide the saved tags"), ("S", "Settings"),
            ("Alt+←  ·  Backspace  ·  mouse back", "Back"), ("Alt+→  ·  mouse forward", "Forward"), ("Esc", "Close what's on top; then clear the ticks"),
            ("Ctrl+T", "New tab"), ("Ctrl+W", "Close the tab"), ("Ctrl+Tab", "Next tab"), ("Middle-click  ·  Ctrl+click", "Open a tag, saved tag or set in a new tab"),
        }),
        ("The grid", new[]
        {
            ("← → ↑ ↓", "Choose the next picture"), ("Home  ·  End", "First / last"), ("Page Up  ·  Page Down", "A screen up / down"), ("Enter  ·  double-click", "Open in the viewer"),
            ("+  ·  −  ·  Ctrl + wheel", "Bigger or smaller tiles"), ("X  ·  Ctrl+click", "Tick or untick"), ("Shift+click", "Tick a run"), ("Ctrl+A", "Tick everything shown"),
            ("Q", "Add the ticked (or chosen) to a queue"), ("D", "Download the chosen picture (Save As)"), ("V", "Favourite"), ("R", "Reshuffle (random order)"), ("F5", "Check this saved tag for new posts"),
        }),
        ("The viewer", new[]
        {
            ("← →  ·  Page Up/Down", "Previous / next"), ("↑ ↓  ·  + −  ·  wheel", "Zoom (↑ ↓ is the volume for videos)"), ("0  ·  1  ·  double-click", "Fit / actual size"),
            ("D", "Download (Save As)"), ("Q", "Add to a queue"), ("V", "Favourite"), ("N", "Notes over the picture on or off"), ("H", "Side panel"), ("Space", "Play or pause a video"),
            ("Shift+←  ·  Shift+→", "5 seconds back / on"), ("Esc  ·  mouse back", "Back to the grid"), ("Shift+click a tag", "Add it to this search"),
            ("Ctrl+←  ·  Ctrl+→", "Previous / next in the parent and children, or the pool"), ("Alt+↑  ·  Alt+↓", "Switch between pools (and parent and children)"),
            ("P", "Hide or show the pools and parent/children strip (stays until you press P again or go back to the grid)"),
        }),
        ("Dialogs and the queue picker", new[] { ("Enter", "Confirm (in the queue picker: add, or make the queue you typed)"), ("↑ ↓", "Choose"), ("Esc", "Cancel") }),
    };

    private void BuildKeys()
    {
        KeysPanel.Children.Clear();
        foreach (var (group, rows) in KeyList)
        {
            var head = Ui.Label(group); head.Margin = new Thickness(0, 12, 0, 6); head.Width = KeyColW - 24;
            KeysPanel.Children.Add(head);
            foreach (var (keys, does) in rows)
            {
                var row = new DockPanel { Width = KeyColW - 24, Margin = new Thickness(0, 2, 24, 2) };
                var wrap = new WrapPanel { Width = 150 };
                foreach (var part in keys.Split("  ·  ", StringSplitOptions.RemoveEmptyEntries))
                {
                    var cap = new Border { Style = Ui.S("Keycap"), Margin = new Thickness(0, 1, 4, 1), HorizontalAlignment = HorizontalAlignment.Left };
                    cap.Child = new TextBlock { Text = part.Trim(), FontFamily = Ui.Mono, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                    wrap.Children.Add(cap);
                }
                DockPanel.SetDock(wrap, Dock.Left); row.Children.Add(wrap);
                row.Children.Add(new TextBlock { Text = does, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
                KeysPanel.Children.Add(row);
            }
        }
    }

    private bool KeysOpen => KeysLayer.Visibility == Visibility.Visible;
    private const double KeyColW = 400;

    /// <summary>The shortcuts card: as many columns as the window has room for, so it's wide and short.</summary>
    private void ToggleKeys()
    {
        if (KeysOpen) { KeysLayer.Visibility = Visibility.Collapsed; View.Focus(); return; }
        int cols = Math.Clamp((int)((ActualWidth - 120) / KeyColW), 1, 4);
        KeysPanel.MaxHeight = double.PositiveInfinity;
        KeysPanel.Measure(new Size(KeyColW, double.PositiveInfinity));
        double oneColumn = KeysPanel.DesiredSize.Height;
        KeysPanel.MaxHeight = Math.Min(Math.Max(200, ActualHeight - 160), oneColumn / cols + 90);
        KeysPanel.Width = cols * KeyColW;
        KeysLayer.Visibility = Visibility.Visible;
        KeysScroll.ScrollToTop();
    }

    private void OnKeysScrim(object s, MouseButtonEventArgs e) { KeysLayer.Visibility = Visibility.Collapsed; View.Focus(); }
    private void OnKeysCardDown(object s, MouseButtonEventArgs e) => e.Handled = true;

    private void OnMouseButtons(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; if (KeysOpen) { ToggleKeys(); return; } if (_tab.Back.Count == 0 && ViewerOpen) CloseViewer(); else GoBack(); }
        else if (e.ChangedButton == MouseButton.XButton2) { e.Handled = true; GoForward(); }
    }

    /// <summary>Esc: closes what's on top first (the keys, the viewer, the log, full screen), then leaves a screen, then clears ticks.</summary>
    private void Back()
    {
        if (KeysOpen) { ToggleKeys(); return; }
        if (ViewerOpen) { CloseViewer(); return; }
        if (LogDrawer.Visibility == Visibility.Visible) { HideLog(); return; }
        if (_fullScreen) { ToggleFullScreen(); return; }
        if (_panelsHidden) { TogglePanels(); return; }
        if (_screen != "Browse") { if (_tab.Back.Count > 0) GoBack(); else ShowScreen("Browse"); return; }
        if (_ticked.Count > 0) { _ticked.Clear(); UpdateTickBar(); View.InvalidateVisual(); return; }
    }

    /// <summary>Whether keys are being typed into something (a box here, or one in a pop-out), so single-key shortcuts stay quiet.</summary>
    private static bool Typing
    {
        get
        {
            var f = Keyboard.FocusedElement as DependencyObject;
            if (f is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox or DatePicker) return true;
            if (f is FrameworkElement fe && fe.TemplatedParent is DatePicker or ComboBox) return true;
            // focus inside a pop-out (the filters, a site's tags…): leave the keys to it
            for (var x = f; x is not null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x))
                if (x is System.Windows.Controls.Primitives.Popup || x.GetType().Name == "PopupRoot") return true;
            return false;
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        // typing in a box: only Esc (leave the box) and the window's Ctrl and Alt keys get through
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox && key != Key.Escape && mods == ModifierKeys.None) return;
        if (key == Key.Escape) { if (Typing && Keyboard.FocusedElement is TextBox) { View.Focus(); e.Handled = true; return; } Back(); e.Handled = true; return; }
        if (mods == ModifierKeys.Alt && key == Key.Left) { GoBack(); e.Handled = true; return; }
        if (mods == ModifierKeys.Alt && key == Key.Right) { GoForward(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && key == Key.T) { NewTab(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && key == Key.W) { CloseTab(_tab); e.Handled = true; return; }
        if (mods.HasFlag(ModifierKeys.Control) && key == Key.Tab && _tabs.Count > 1) { int i = _tabs.IndexOf(_tab); SwitchTab(_tabs[(i + (mods.HasFlag(ModifierKeys.Shift) ? _tabs.Count - 1 : 1)) % _tabs.Count]); e.Handled = true; return; }
        if (KeysOpen) { if (key == Key.K) ToggleKeys(); e.Handled = true; return; }
        if (key == Key.F11) { ToggleFullScreen(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && key == Key.F) { FocusSearch(); e.Handled = true; return; }
        if (Typing) return;
        if (ViewerOpen && mods == ModifierKeys.Control && key is Key.Left or Key.Right) { StripStep(key == Key.Right ? 1 : -1); e.Handled = true; return; }
        if (ViewerOpen && mods == ModifierKeys.Alt && key is Key.Up or Key.Down) { StripTabStep(key == Key.Down ? 1 : -1); e.Handled = true; return; }
        if (ViewerOpen && mods != ModifierKeys.Control && ViewerKey(key, mods)) { e.Handled = true; return; }
        if (key == Key.Back && mods == ModifierKeys.None) { GoBack(); e.Handled = true; return; }
        bool handled = true;
        switch (key)
        {
            case Key.K when mods == ModifierKeys.None: ToggleKeys(); break;
            case Key.Oem2 when mods == ModifierKeys.None: case Key.Divide: FocusSearch(); break;
            case Key.F when mods == ModifierKeys.None: ToggleFullScreen(); break;
            case Key.H when mods == ModifierKeys.None: TogglePanels(); break;
            case Key.L when mods == ModifierKeys.None: ToggleLog(); break;
            case Key.M when mods == ModifierKeys.None: ToggleRail(); break;
            case Key.B when mods == ModifierKeys.None: ToggleSidebar(); break;
            case Key.S when mods == ModifierKeys.None: ShowScreen(_screen == "Settings" ? "Browse" : "Settings"); break;
            default: handled = _screen == "Browse" && GridKey(key, mods); break;
        }
        if (handled) e.Handled = true;
    }

    private void FocusSearch() { if (_screen != "Browse") ShowScreen("Browse"); if (_panelsHidden) TogglePanels(); SearchBox.Focus(); SearchBox.SelectAll(); }

    private bool GridKey(Key key, ModifierKeys mods)
    {
        int sel = View.SelectedIndex, n = View.Items.Count;
        void Go(int i) { if (i < 0 || i >= n) return; View.SelectedIndex = i; View.Reveal(i); if (mods.HasFlag(ModifierKeys.Shift) && _tickAnchor >= 0) { _ticked.Clear(); for (int k = Math.Min(_tickAnchor, i); k <= Math.Max(_tickAnchor, i); k++) _ticked.Add(View.Items[k].Key); UpdateTickBar(); View.InvalidateVisual(); } }
        switch (key)
        {
            case Key.Right: Go(sel < 0 ? 0 : View.Neighbour(sel, 1, 0)); return true;
            case Key.Left: Go(sel < 0 ? 0 : View.Neighbour(sel, -1, 0)); return true;
            case Key.Down: Go(sel < 0 ? 0 : View.Neighbour(sel, 0, 1)); return true;
            case Key.Up: Go(sel < 0 ? 0 : View.Neighbour(sel, 0, -1)); return true;
            case Key.Home: Go(0); return true;
            case Key.End: Go(n - 1); return true;
            case Key.PageDown: Go(sel < 0 ? 0 : View.PageJump(sel, 1)); return true;
            case Key.PageUp: Go(sel < 0 ? 0 : View.PageJump(sel, -1)); return true;
            case Key.Enter: if (sel >= 0) OpenViewer(sel, mods.HasFlag(ModifierKeys.Control)); return true;
            case Key.OemPlus: case Key.Add: View.TileSize *= 1.12; SizeSlider.Value = View.TileSize; return true;
            case Key.OemMinus: case Key.Subtract: View.TileSize /= 1.12; SizeSlider.Value = View.TileSize; return true;
            case Key.A when mods == ModifierKeys.Control: foreach (var x in View.Items) _ticked.Add(x.Key); UpdateTickBar(); View.InvalidateVisual(); return true;
            case Key.X when mods == ModifierKeys.None: if (sel >= 0) { var k = View.Items[sel].Key; if (!_ticked.Add(k)) _ticked.Remove(k); _tickAnchor = sel; UpdateTickBar(); View.InvalidateVisual(); } return true;
            case Key.Q when mods == ModifierKeys.None: AddToQueue(TickedOrSelected().Select(x => x.Best).ToList()); return true;
            case Key.D when mods == ModifierKeys.None: { var t = TickedOrSelected(); if (t.Count == 1) _ = SaveAs(t[0].Best); else DownloadNow(t); return true; }
            case Key.V when mods == ModifierKeys.None: _ = Favourite(TickedOrSelected()); return true;
            case Key.R when mods == ModifierKeys.None: SetSort(new() { new SortLevel(SortKey.Random, false) }); return true;
            case Key.F5: foreach (var id in _current?.SearchIds ?? new()) _indexer.Enqueue(id, first: true); if (_current?.Feed is not null) Reload(false, true); Toast("Checking for new posts."); return true;
        }
        return false;
    }
}
