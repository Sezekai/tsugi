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
    private void QueuesTick(object? s, EventArgs e) { _queuesTimer.Stop(); if (_screen == "Queues") ShowQueues(); }
    private void QueueItemChanged() { if (_screen == "Queues") RefreshQueuesSoon(); View.InvalidateVisual(); }

    private void ShowQueues()
    {
        var queues = _db.Queues();
        if (_queueSel < 0 || queues.All(q => q.Id != _queueSel)) _queueSel = queues.FirstOrDefault()?.Id ?? -1;
        var grid = new Grid { Margin = new Thickness(24, 0, 24, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        // ---- left: the queues ----
        var left = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var find = new TextBox { Text = _queueFind, ToolTip = "Find a queue" };
        find.TextChanged += (_, _) => { _queueFind = find.Text; RefreshQueuesSoon(); };
        top.Children.Add(find);
        var bulk = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        var dlTicked = Ui.Btn(_queueTicks.Count > 0 ? $"Download {_queueTicks.Count} ticked" : "Download all waiting", () =>
        {
            var ids = _queueTicks.Count > 0 ? _queueTicks.ToList() : _db.Queues().Where(q => q.Count - q.Done - q.Skipped > 0).Select(q => q.Id).ToList();
            if (ids.Count == 0) { Toast("Nothing waiting to download."); return; }
            _downloader.Parallel = _settings.ParallelDownloads;
            _downloader.Start(ids);
            Toast($"Downloading {Human.Count(ids.Count, "queue", "queues")}.");
            RefreshQueuesSoon();
        }, "Primary");
        bulk.Children.Add(dlTicked);
        if (_downloader.Running) { var stop = Ui.Btn("Stop downloading", () => _downloader.Stop()); stop.Margin = new Thickness(6, 0, 0, 0); bulk.Children.Add(stop); }
        top.Children.Add(bulk);
        DockPanel.SetDock(top, Dock.Top); left.Children.Add(top);
        var list = new StackPanel();
        foreach (var q in queues.Where(q => _queueFind.Trim().Length == 0 || q.Name.Contains(_queueFind.Trim(), StringComparison.OrdinalIgnoreCase)))
            list.Children.Add(QueueRow(q));
        if (queues.Count == 0) list.Children.Add(Ui.Note("No queues yet. In Browse, tick pictures (or choose one) and press Q, or use Queue all… to add every result."));
        left.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var leftCard = new Border { Child = left, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(12) };
        grid.Children.Add(leftCard);

        // ---- right: the chosen queue ----
        var q0 = queues.FirstOrDefault(q => q.Id == _queueSel);
        var right = q0 is null ? (UIElement)Ui.Note("Choose a queue.") : QueueDetail(q0);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        ShowPage("Queues", "Download queues: add pictures from anywhere, download each queue when you like.", grid);
    }

    private UIElement QueueRow(QueueInfo q)
    {
        bool on = q.Id == _queueSel;
        var row = new DockPanel();
        var tick = new CheckBox { IsChecked = _queueTicks.Contains(q.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Tick to download several queues together" };
        tick.Click += (_, _) => { if (tick.IsChecked == true) _queueTicks.Add(q.Id); else _queueTicks.Remove(q.Id); RefreshQueuesSoon(); };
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
        b.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not CheckBox) { _queueSel = q.Id; ShowQueues(); } };
        return b;
    }

    private UIElement QueueDetail(QueueInfo q)
    {
        var items = _db.QueueItems(q.Id);
        var dock = new DockPanel();
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var title = new DockPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        bool running = _downloader.Queues.Contains(q.Id);
        int waiting = items.Count(i => i.State is ItemState.Queued or ItemState.Downloading or ItemState.Failed);
        void Act(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(6, 0, 0, 6); actions.Children.Add(b); }
        if (running) Act("Stop", () => _downloader.Stop(), null, "Stop downloading (finished files are kept)");
        else Act(waiting > 0 ? $"Download {waiting:N0}" : "Download", () => { _downloader.Parallel = _settings.ParallelDownloads; _downloader.Start(new[] { q.Id }); RefreshQueuesSoon(); }, "Primary");
        if (q.Failed > 0) Act($"Retry {q.Failed} failed", () => { _db.RetryFailed(q.Id); RefreshQueuesSoon(); });
        if (q.Done + q.Skipped > 0) Act("Remove finished", () => { _db.RemoveFinished(q.Id); _marks.RefreshQueued(); RefreshQueuesSoon(); }, "Ghost", "Take downloaded and skipped items off the list (the files stay)");
        Act(q.Pinned ? "Unpin" : "Pin", () => { _db.UpdateQueue(q.Id, q.Name, q.Folder, !q.Pinned); RefreshQueuesSoon(); }, "Ghost");
        Act("Rename…", () => { if (Ui.Ask(this, "Rename queue", "A new name:", q.Name, "Rename", t => t.Trim().Length == 0 ? "Give it a name." : null) is { } n) { _db.UpdateQueue(q.Id, n.Trim(), q.Folder, q.Pinned); RefreshQueuesSoon(); } }, "Ghost");
        Act("Delete queue…", () =>
        {
            if (!Dialog.Ask(this, $"Delete the queue \"{q.Name}\"?", $"Its list of {Human.Count(items.Count, "item", "items")} is forgotten. Files already downloaded stay where they are.", "Delete queue", true)) return;
            if (running) _downloader.Stop();
            _db.DeleteQueue(q.Id); _marks.RefreshQueued(); _queueSel = -1; RefreshQueuesSoon(); ShowQueues();
        }, "DangerGhost");
        DockPanel.SetDock(actions, Dock.Right); title.Children.Add(actions);
        title.Children.Add(new TextBlock { Text = q.Name, FontSize = (double)FindResource("TitleSize"), FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(title);
        // the folder
        var folderRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        string folder = q.Folder.Length > 0 ? q.Folder : Path.Combine(_settings.DownloadsDir, FileNames.Safe(q.Name));
        var change = Ui.Btn("Change…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = $"Where \"{q.Name}\" downloads to" };
            if (Directory.Exists(folder)) dlg.InitialDirectory = folder;
            if (dlg.ShowDialog(this) == true) { _db.UpdateQueue(q.Id, q.Name, dlg.FolderName, q.Pinned); RefreshQueuesSoon(); }
        });
        var open = Ui.Btn("Open folder", () => { Directory.CreateDirectory(folder); OpenPath(folder); }, "Ghost");
        open.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(open, Dock.Right); folderRow.Children.Add(open);
        DockPanel.SetDock(change, Dock.Right); folderRow.Children.Add(change);
        folderRow.Children.Add(new TextBlock { Text = "Saves to  " + folder, Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(folderRow);
        var summary = $"{items.Count:N0} items · {items.Count(i => i.State == ItemState.Done):N0} downloaded · {items.Count(i => i.State == ItemState.Skipped):N0} skipped · {items.Count(i => i.State == ItemState.Failed):N0} failed · {items.Count(i => i.State == ItemState.Queued):N0} waiting";
        head.Children.Add(new TextBlock { Text = summary, Foreground = Ui.R("Faint"), Margin = new Thickness(0, 6, 0, 0) });
        DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);

        // the items
        var list = new StackPanel();
        var states = new[] { ItemState.Downloading, ItemState.Failed, ItemState.Queued, ItemState.Skipped, ItemState.Done };
        foreach (var i in items.OrderBy(i => Array.IndexOf(states, i.State)).ThenBy(i => i.Added).Take(2000))
            list.Children.Add(ItemRow(q, i));
        if (items.Count > 2000) list.Children.Add(Ui.Note($"And {items.Count - 2000:N0} more."));
        if (items.Count == 0) list.Children.Add(Ui.Note("This queue is empty."));
        var card = new Border { Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(8) };
        dock.Children.Add(card);
        return dock;
    }

    private UIElement ItemRow(QueueInfo q, QueueItem i)
    {
        var row = new DockPanel { Margin = new Thickness(4, 2, 4, 2) };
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
        var remove = Ui.IconBtn("\uE711", () => { _db.RemoveItems(q.Id, new[] { i.Key }); _marks.RefreshQueued(); RefreshQueuesSoon(); }, "Take off this queue");
        remove.Width = 24; remove.Height = 24;
        DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
        if (i.Path.Length > 0 && File.Exists(i.Path)) { var show = Ui.IconBtn("\uE838", () => ShowInExplorer(i.Path), "Show the file"); show.Width = 24; show.Height = 24; DockPanel.SetDock(show, Dock.Right); row.Children.Add(show); }
        var text = new StackPanel();
        string name = i.Path.Length > 0 ? Path.GetFileName(i.Path) : i.Post.FileUrl.Length > 0 ? FileNames.WebName(i.Post) : $"{Sites.Name(i.Post.Site)} #{i.Post.Id}";
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        string meta = string.Join(" · ", new[] { i.Post.Width > 0 ? $"{i.Post.Width}×{i.Post.Height}" : null, i.Post.FileSize > 0 ? Human.Size(i.Post.FileSize) : null, i.Note.Length > 0 ? i.Note : null }.Where(x => x is not null));
        if (meta.Length > 0) text.Children.Add(new TextBlock { Text = meta, Foreground = i.State == ItemState.Failed ? Ui.R("Warn") : Ui.R("Faint"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        return row;
    }
}
