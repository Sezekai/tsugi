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

    private void UpdatePills()
    {
        var want = new List<(string key, string label, JobProgress job)>();
        if (_downloader.Running && _downloader.Progress is { } d) want.Add(("download", "Downloading", d));
        if (_indexer.Current?.Progress is { Finished: false } i) want.Add(("index", _indexer.Waiting > 0 ? $"Indexing ({_indexer.Waiting + 1})" : "Indexing", i));
        if (_ownedScan.Running && _ownedScan.Progress is { } o) want.Add(("owned", "Finding your files", o));
        if (_updateJob is { Finished: false } u) want.Add(("update", "Updating", u));
        while (Pills.Children.Count > want.Count) Pills.Children.RemoveAt(Pills.Children.Count - 1);
        for (int k = 0; k < want.Count; k++)
        {
            var (key, label, job) = want[k];
            if (k >= Pills.Children.Count) Pills.Children.Add(MakePill());
            var pill = (Border)Pills.Children[k];
            var sp = (StackPanel)pill.Child;
            ((TextBlock)sp.Children[1]).Text = job.SizeKnown ? $"{label} {job.Done:N0}/{job.Total:N0}" : label;
            var bar = (ProgressBar)sp.Children[2]; bar.IsIndeterminate = !job.SizeKnown; bar.Value = job.Fraction;
            ((TextBlock)sp.Children[3]).Text = job.SizeKnown ? $"{job.Fraction * 100:0}%" : "";
            pill.Tag = key;
        }
        if (++_pillTicks % 10 == 1) SetRailBadge("Queues", _db.Queues().Sum(q => Math.Max(0, q.Count - q.Done - q.Skipped)));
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
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.45 },
        };
        Toasts.Children.Add(card);
        while (Toasts.Children.Count > 4) Toasts.Children.RemoveAt(0);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 7 : 5) };
        timer.Tick += (_, _) => { timer.Stop(); Toasts.Children.Remove(card); };
        timer.Start();
        if (error) AppLog.Warn(text);
    }

    // ---- the log drawer ----

    private void ToggleLog() { if (LogDrawer.Visibility == Visibility.Visible) HideLog(); else ShowLog(); }
    private void ShowLog()
    {
        if (LogDrawer.Visibility == Visibility.Visible) return;
        LogBox.Text = string.Join(Environment.NewLine, AppLog.All.Select(l => l.ToString()));
        LogDrawer.Visibility = Visibility.Visible;
        LogBox.ScrollToEnd();
    }
    private void HideLog() { LogDrawer.Visibility = Visibility.Collapsed; View.Focus(); }
    private void AppendLog(AppLog.Line line) { LogBox.AppendText((LogBox.Text.Length > 0 ? Environment.NewLine : "") + line); LogBox.ScrollToEnd(); }
    private void OnLogButton(object s, RoutedEventArgs e) => ToggleLog();
    private void OnLogClear(object s, RoutedEventArgs e) { AppLog.Clear(); LogBox.Clear(); }
    private void OnLogCopy(object s, RoutedEventArgs e) { try { Clipboard.SetText(LogBox.Text); Toast("The log is on the clipboard."); } catch { } }
    private void OnLogsFolder(object s, RoutedEventArgs e) { Directory.CreateDirectory(AppPaths.Logs); OpenPath(AppPaths.Logs); }

    private static void OpenPath(string p) { try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch { } }

    // ---- keyboard ----

    private static readonly (string group, (string keys, string does)[] rows)[] KeyList =
    {
        ("Anywhere", new[]
        {
            ("K", "Open or close this list"), ("/  ·  Ctrl+F", "Search (the search box)"), ("F  ·  F11", "Full screen"), ("H", "Hide the bars, so only the pictures show (in the viewer: its panel)"),
            ("L", "Open or close the log"), ("M", "Show or hide the rail"), ("B", "Show or hide the saved tags list"), ("S", "Settings"), ("Esc  ·  mouse back", "Close or leave, innermost first; then clear the ticks"),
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
            ("Shift+←  ·  Shift+→", "5 seconds back / on"), ("Esc  ·  Backspace  ·  mouse back", "Back to the grid"),
        }),
        ("Dialogs", new[] { ("Enter", "Confirm"), ("Esc", "Cancel") }),
    };

    private void BuildKeys()
    {
        KeysPanel.Children.Clear();
        foreach (var (group, rows) in KeyList)
        {
            KeysPanel.Children.Add(new TextBlock { Text = group, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 8, 0, 4), Width = 340 });
            foreach (var (keys, does) in rows)
            {
                var row = new DockPanel { Width = 340, Margin = new Thickness(0, 2, 12, 2) };
                var wrap = new WrapPanel { Width = 170 };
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

    private void ToggleKeys()
    {
        if (KeysOpen) { KeysLayer.Visibility = Visibility.Collapsed; View.Focus(); return; }
        double maxH = Math.Max(200, ActualHeight - 140);
        int cols = Math.Max(1, (int)((ActualWidth - 100) / 352));
        KeysPanel.MaxWidth = cols * 352;
        KeysPanel.MaxHeight = double.PositiveInfinity;
        KeysPanel.Measure(new Size(352, double.PositiveInfinity));
        double oneColumn = KeysPanel.DesiredSize.Height;
        int needed = (int)Math.Ceiling(oneColumn / maxH);
        KeysPanel.MaxHeight = needed <= cols ? maxH : oneColumn / cols + 60;
        KeysLayer.Visibility = Visibility.Visible;
        KeysScroll.ScrollToTop();
    }

    private void OnKeysScrim(object s, MouseButtonEventArgs e) { KeysLayer.Visibility = Visibility.Collapsed; View.Focus(); }
    private void OnKeysCardDown(object s, MouseButtonEventArgs e) => e.Handled = true;

    private void OnMouseButtons(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { e.Handled = true; Back(); }
    }

    /// <summary>Back (Esc, mouse back): closes what's on top first, then goes back.</summary>
    private void Back()
    {
        if (KeysOpen) { ToggleKeys(); return; }
        if (ViewerOpen) { CloseViewer(); return; }
        if (LogDrawer.Visibility == Visibility.Visible) { HideLog(); return; }
        if (_fullScreen) { ToggleFullScreen(); return; }
        if (_panelsHidden) { TogglePanels(); return; }
        if (_screen != "Browse") { ShowScreen("Browse"); return; }
        if (_ticked.Count > 0) { _ticked.Clear(); UpdateTickBar(); View.InvalidateVisual(); return; }
    }

    private bool Typing => Keyboard.FocusedElement is TextBox or ComboBox or DatePicker || Keyboard.FocusedElement is FrameworkElement fe && fe.TemplatedParent is DatePicker;

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (key == Key.Escape) { if (Typing && Keyboard.FocusedElement is TextBox) { View.Focus(); e.Handled = true; return; } Back(); e.Handled = true; return; }
        if (KeysOpen) { if (key == Key.K) ToggleKeys(); e.Handled = true; return; }
        if (key == Key.F11) { ToggleFullScreen(); e.Handled = true; return; }
        if (mods == ModifierKeys.Control && key == Key.F) { FocusSearch(); e.Handled = true; return; }
        if (Typing) return;
        if (ViewerOpen && mods != ModifierKeys.Control && ViewerKey(key, mods)) { e.Handled = true; return; }
        if (key == Key.Back && mods == ModifierKeys.None) { Back(); e.Handled = true; return; }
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
            case Key.Enter: if (sel >= 0) OpenViewer(sel); return true;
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
