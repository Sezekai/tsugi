using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// The Queues screen: every queue (pinned first, then newest, with a search and counts) on the left; the chosen one's folder,
/// actions and items on the right. Download any of them whenever you like; remove or delete them after.
/// </summary>
public partial class MainWindow
{
    private long _queueSel = -1;
    private readonly HashSet<long> _queueTicks = new();
    private string _queueFind = "";
    private readonly DispatcherTimer _queuesTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private void RefreshQueuesSoon()
    {
        if (_screen != "Queues") return;
        _queuesTimer.Tick -= QueuesTick; _queuesTimer.Tick += QueuesTick;
        _queuesTimer.Start();
    }
    private void QueuesTick(object? s, EventArgs e) { _queuesTimer.Stop(); if (_screen == "Queues") UpdateQueues(); }
    private void QueueItemChanged() { if (_screen == "Queues") RefreshQueuesSoon(); }

    private VList? _qList, _qItems;
    private ContentControl? _qHead;
    private Button? _qBulk;

    /// <summary>Reads the queues in the background, then refreshes the lists in place (they keep their scroll position).</summary>
    private void UpdateQueues()
    {
        if (_qList is null || _qItems is null) { ShowQueues(); return; }
        long sel = _queueSel;
        Task.Run(() => { var qs = _db.Queues(); var items = qs.Any(q => q.Id == sel) ? _db.QueueItems(sel) : new List<QueueItem>(); return (qs, items); })
            .ContinueWith(t =>
            {
                if (t.Exception is not null || _screen != "Queues" || _qList is null) return;
                var (queues, items) = t.Result;
                FillQueues(queues, items);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void FillQueues(List<QueueInfo> queues, List<QueueItem> items)
    {
        if (_queueSel < 0 || queues.All(q => q.Id != _queueSel)) { _queueSel = queues.FirstOrDefault()?.Id ?? -1; if (_queueSel >= 0) { UpdateQueues(); return; } }
        var shown = queues.Where(q => _queueFind.Trim().Length == 0 || q.Name.Contains(_queueFind.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        KeepScroll(_qList!, () => { if (queues.Count == 0) _qList!.Set(new[] { 0 }, _ => Ui.Note("No queues yet. In Browse, tick pictures (or choose one) and press Q, or use Queue all… to add every result.")); else _qList!.Set(shown, QueueRow); });
        if (_qBulk is not null) _qBulk.Content = _queueTicks.Count > 0 ? $"Download {_queueTicks.Count} ticked" : "Download all waiting";
        var q0 = queues.FirstOrDefault(q => q.Id == _queueSel);
        _qHead!.Content = q0 is null ? Ui.Note("Choose a queue.") : QueueHead(q0, items);
        var states = new[] { ItemState.Downloading, ItemState.Failed, ItemState.Queued, ItemState.Skipped, ItemState.Done };
        var ordered = items.OrderBy(i => Array.IndexOf(states, i.State)).ThenBy(i => i.Added).ToList();
        KeepScroll(_qItems!, () =>
        {
            if (q0 is null) _qItems!.Set(Array.Empty<QueueItem>(), _ => new Border());
            else if (ordered.Count == 0) _qItems!.Set(new[] { 0 }, _ => Ui.Note("This queue is empty."));
            else _qItems!.Set(ordered, i => ItemRow(q0, i));
        });
    }

    private void KeepScroll(VList l, Action set)
    {
        var sv = l.Scroller; double off = sv?.VerticalOffset ?? 0;
        set();
        if (sv is not null && off > 0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => sv.ScrollToVerticalOffset(off));
    }

    private void ShowQueues()
    {
        var queues = new List<QueueInfo>();
        if (_queueSel < 0 || queues.All(q => q.Id != _queueSel)) _queueSel = queues.FirstOrDefault()?.Id ?? -1;
        var grid = new Grid { Margin = new Thickness(28, 0, 28, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        // ---- left: the queues ----
        var left = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var find = new TextBox { Text = _queueFind, ToolTip = "Find a queue" };
        find.TextChanged += (_, _) => { _queueFind = find.Text; UpdateQueues(); };
        top.Children.Add(Ui.WithHint(find, "Find a queue"));
        var bulk = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var dlTicked = _qBulk = Ui.Btn(_queueTicks.Count > 0 ? $"Download {_queueTicks.Count} ticked" : "Download all waiting", () =>
        {
            var ids = _queueTicks.Count > 0 ? _queueTicks.ToList() : _db.Queues().Where(q => q.Count - q.Done - q.Skipped > 0).Select(q => q.Id).ToList();
            if (ids.Count == 0) { Toast("Nothing waiting to download."); return; }
            _downloader.Parallel = _settings.ParallelDownloads;
            _downloader.Start(ids);
            Toast($"Downloading {Human.Count(ids.Count, "queue", "queues")}.");
            UpdateQueues();
        }, "Primary");
        bulk.Children.Add(dlTicked);
        if (_downloader.Running) { var stop = Ui.Btn("Stop downloading", () => _downloader.Stop()); stop.Margin = new Thickness(6, 0, 0, 0); bulk.Children.Add(stop); }
        top.Children.Add(bulk);
        DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
        _qList = new VList();
        left.Children.Add(_qList);
        var leftCard = new Border { Child = left, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(14) };
        grid.Children.Add(leftCard);

        // ---- right: the chosen queue ----
        var right = new DockPanel();
        _qHead = new ContentControl { Focusable = false };
        DockPanel.SetDock(_qHead, Dock.Top); right.Children.Add(_qHead);
        _qItems = new VList();
        right.Children.Add(new Border { Child = _qItems, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(8) });
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        ShowPage("Queues", "Download queues: add pictures from anywhere, download each queue when you like.", grid);
        UpdateQueues();
    }

    private FrameworkElement QueueRow(QueueInfo q)
    {
        bool on = q.Id == _queueSel;
        var row = new DockPanel();
        var tick = new CheckBox { IsChecked = _queueTicks.Contains(q.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Tick to download several queues together" };
        tick.Click += (_, _) => { if (tick.IsChecked == true) _queueTicks.Add(q.Id); else _queueTicks.Remove(q.Id); if (_qBulk is not null) _qBulk.Content = _queueTicks.Count > 0 ? $"Download {_queueTicks.Count} ticked" : "Download all waiting"; };
        DockPanel.SetDock(tick, Dock.Left); row.Children.Add(tick);
        int waiting = q.Count - q.Done - q.Skipped;
        bool running = _downloader.Queues.Contains(q.Id);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = Human.Count(q.Count, "item", "items"), Foreground = Ui.R("Sec"), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 });
        right.Children.Add(new TextBlock { Text = running ? "downloading" : waiting == 0 && q.Count > 0 ? "done" : q.Failed > 0 ? $"{q.Failed} failed" : waiting > 0 ? $"{waiting:N0} waiting" : "", Foreground = running ? Ui.R("Accent") : q.Failed > 0 ? Ui.R("Warn") : Ui.R("Faint"), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 });
        DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        var name = new StackPanel();
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        if (q.Pinned) title.Children.Add(new TextBlock { Text = "\uE718", FontFamily = Ui.Icons, FontSize = 11, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 2, 6, 0) });
        title.Children.Add(new TextBlock { Text = q.Name, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? Ui.R("Accent") : Ui.R("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        name.Children.Add(title);
        name.Children.Add(new TextBlock { Text = q.Created.ToLocalTime().ToString("d MMM yyyy"), Foreground = Ui.R("Faint"), FontSize = 12 });
        row.Children.Add(name);
        var b = new Border { Child = row, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(6), Background = on ? Ui.R("Raised") : Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 1, 0, 1) };
        b.MouseEnter += (_, _) => { if (!on) b.Background = Ui.R("Raised"); };
        b.MouseLeave += (_, _) => { if (!on) b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject o && FindParent<CheckBox>(o) is null) { _queueSel = q.Id; UpdateQueues(); } };
        return b;
    }

    private UIElement QueueHead(QueueInfo q, List<QueueItem> items)
    {
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var title = new DockPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        bool running = _downloader.Queues.Contains(q.Id);
        int waiting = items.Count(i => i.State is ItemState.Queued or ItemState.Downloading or ItemState.Failed);
        void Act(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(6, 0, 0, 6); actions.Children.Add(b); }
        if (running) Act("Stop", () => _downloader.Stop(), null, "Stop downloading (finished files are kept)");
        else Act(waiting > 0 ? $"Download {waiting:N0}" : "Download", () => { _downloader.Parallel = _settings.ParallelDownloads; _downloader.Start(new[] { q.Id }); UpdateQueues(); }, "Primary");
        if (q.Failed > 0) Act($"Retry {q.Failed} failed", () => { _db.RetryFailed(q.Id); UpdateQueues(); });
        if (q.Done + q.Skipped > 0) Act("Remove finished", () => { _db.RemoveFinished(q.Id); Task.Run(() => _marks.RefreshQueued()); UpdateQueues(); }, "Ghost", "Take downloaded and skipped items off the list (the files stay)");
        Act(q.Pinned ? "Unpin" : "Pin", () => { _db.UpdateQueue(q.Id, q.Name, q.Folder, !q.Pinned); UpdateQueues(); }, "Ghost");
        Act("Rename…", () => { if (Ui.Ask(this, "Rename queue", "A new name:", q.Name, "Rename", t => t.Trim().Length == 0 ? "Give it a name." : null) is { } n) { _db.UpdateQueue(q.Id, n.Trim(), q.Folder, q.Pinned); UpdateQueues(); } }, "Ghost");
        Act("Delete queue…", () =>
        {
            if (!Dialog.Ask(this, $"Delete the queue \"{q.Name}\"?", $"Its list of {Human.Count(items.Count, "item", "items")} is forgotten. Files already downloaded stay where they are.", "Delete queue", true)) return;
            if (running) _downloader.Stop();
            _db.DeleteQueue(q.Id); Task.Run(() => _marks.RefreshQueued()); _queueSel = -1; UpdateQueues();
        }, "DangerGhost");
        var qt = Ui.Title(q.Name); qt.TextWrapping = TextWrapping.Wrap; qt.Margin = new Thickness(0, 0, 0, 8);
        head.Children.Add(qt);
        actions.HorizontalAlignment = HorizontalAlignment.Left;
        head.Children.Add(actions);
        // the folder
        var folderRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        string folder = q.Folder.Length > 0 ? q.Folder : Path.Combine(_settings.DownloadsDir, FileNames.Safe(q.Name));
        var change = Ui.Btn("Change…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Where \"{q.Name}\" downloads to" };
            if (Directory.Exists(folder)) dlg.InitialDirectory = folder;
            if (dlg.ShowDialog(this) == true) { _db.UpdateQueue(q.Id, q.Name, dlg.FolderName, q.Pinned); UpdateQueues(); }
        });
        var open = Ui.Btn("Open folder", () => { Directory.CreateDirectory(folder); OpenPath(folder); }, "Ghost");
        open.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(open, Dock.Right); folderRow.Children.Add(open);
        DockPanel.SetDock(change, Dock.Right); folderRow.Children.Add(change);
        folderRow.Children.Add(new TextBlock { Text = "Saves to  " + folder, Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(folderRow);
        var favSw = new CheckBox { Style = Ui.S("Switch"), IsChecked = !_settings.NoFavouriteQueues.Contains(q.Id), Margin = new Thickness(0, 8, 0, 0),
            Content = "Favourite pictures added to this queue", ToolTip = "When on (and Settings → Browsing → favourite what you download or queue is on), pictures added here are favourited on their sites" };
        favSw.Checked += (_, _) => { _settings.NoFavouriteQueues.Remove(q.Id); _settings.Save(); };
        favSw.Unchecked += (_, _) => { _settings.NoFavouriteQueues.Add(q.Id); _settings.Save(); };
        head.Children.Add(favSw);
        var summary = $"{items.Count:N0} items · {items.Count(i => i.State == ItemState.Done):N0} downloaded · {items.Count(i => i.State == ItemState.Skipped):N0} skipped · {items.Count(i => i.State == ItemState.Failed):N0} failed · {items.Count(i => i.State == ItemState.Queued):N0} waiting";
        head.Children.Add(new TextBlock { Text = summary, Foreground = Ui.R("Faint"), Margin = new Thickness(0, 6, 0, 0) });
        return head;
    }

    private FrameworkElement ItemRow(QueueInfo q, QueueItem i)
    {
        var row = new DockPanel { Margin = new Thickness(6, 3, 6, 3), MinHeight = 36 };
        var (glyph, brush, word) = i.State switch
        {
            ItemState.Done => ("\uE73E", "Ok", "Downloaded"), ItemState.Failed => ("\uE783", "Danger", "Failed"), ItemState.Skipped => ("\uE8D8", "Sec", "Skipped"),
            ItemState.Downloading => ("\uE896", "Accent", "Downloading"), _ => ("\uE823", "Faint", "Queued"),
        };
        var icon = new TextBlock { Text = glyph, FontFamily = Ui.Icons, Foreground = Ui.R(brush), Width = 22, VerticalAlignment = VerticalAlignment.Center, ToolTip = word };
        DockPanel.SetDock(icon, Dock.Left); row.Children.Add(icon);
        var badge = new Border { Background = Ui.Brush(Sites.Colour(i.Post.Site)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        badge.Child = new TextBlock { Text = Sites.Badge(i.Post.Site), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
        DockPanel.SetDock(badge, Dock.Left); row.Children.Add(badge);
        var remove = Ui.IconBtn("\uE711", () => { _db.RemoveItems(q.Id, new[] { i.Key }); Task.Run(() => _marks.RefreshQueued()); UpdateQueues(); }, "Take off this queue");
        remove.Width = 24; remove.Height = 24;
        DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
        if (i.Path.Length > 0 && i.State == ItemState.Done) { var show = Ui.IconBtn("\uE838", () => ShowInExplorer(i.Path), "Show the file"); show.Width = 24; show.Height = 24; DockPanel.SetDock(show, Dock.Right); row.Children.Add(show); }
        var text = new StackPanel();
        string name = i.Path.Length > 0 ? Path.GetFileName(i.Path) : i.Post.FileUrl.Length > 0 ? FileNames.WebName(i.Post) : $"{Sites.Name(i.Post.Site)} #{i.Post.Id}";
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        string meta = string.Join(" · ", new[] { i.Post.Width > 0 ? $"{i.Post.Width}×{i.Post.Height}" : null, i.Post.FileSize > 0 ? Human.Size(i.Post.FileSize) : null, i.Note.Length > 0 ? i.Note : null }.Where(x => x is not null));
        if (meta.Length > 0) text.Children.Add(new TextBlock { Text = meta, Foreground = i.State == ItemState.Failed ? Ui.R("Warn") : Ui.R("Faint"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        return row;
    }
}
