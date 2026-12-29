using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// The History screen: searches, saved tags opened, pictures viewed, downloads (one at a time or from queues), pictures added to
/// queues and favourites, newest first and grouped by day. Filter by kind, find by words, open anything again.
/// </summary>
public partial class MainWindow
{
    private string _histFilter = "All";
    private string _histFind = "";

    private static readonly (string id, string label, HistoryKind[] kinds)[] HistoryFilters =
    {
        ("All", "Everything", Array.Empty<HistoryKind>()),
        ("Searches", "Searches", new[] { HistoryKind.Search }),
        ("Saved", "Saved tags", new[] { HistoryKind.SavedTag }),
        ("Viewed", "Pictures viewed", new[] { HistoryKind.Viewed }),
        ("Downloads", "Downloads", new[] { HistoryKind.Download }),
        ("QueueDownloads", "Queue downloads", new[] { HistoryKind.QueueDownload }),
        ("Queued", "Added to queues", new[] { HistoryKind.Queued }),
        ("Favourites", "Favourites", new[] { HistoryKind.Favourite, HistoryKind.Unfavourite }),
    };

    /// <summary>Adds to the history in the background (unless history is turned off).</summary>
    private void Remember(HistoryEntry h)
    {
        if (!_settings.KeepHistory) return;
        Task.Run(() => { try { _db.AddHistory(h); } catch (Exception e) { AppLog.Warn("Couldn't add to the history: " + e.Message); } });
    }

    private VList? _histList;
    private TextBlock? _histCount;

    private void ShowHistory()
    {
        var dock = new DockPanel { Margin = new Thickness(28, 0, 28, 16) };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var clear = Ui.Btn("Clear…", ClearHistory, "Outline", "Forget the history shown (the filter you've chosen), or all of it");
        DockPanel.SetDock(clear, Dock.Right); bar.Children.Add(clear);
        var find = new TextBox { Text = _histFind, Width = 260, Padding = new Thickness(30, 0, 10, 0), ToolTip = "Find in the history" };
        var findWrap = new Grid { Margin = new Thickness(16, 0, 10, 0) };
        findWrap.Children.Add(Ui.WithHint(find, "    Find…"));
        findWrap.Children.Add(new TextBlock { Text = "\uE721", FontFamily = Ui.Icons, FontSize = 12, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0), IsHitTestVisible = false });
        DockPanel.SetDock(findWrap, Dock.Right); bar.Children.Add(findWrap);
        var tabs = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (id, label, _) in HistoryFilters)
        {
            var rb = new RadioButton { Content = label, Style = Ui.S("Tab"), GroupName = "hist", IsChecked = _histFilter == id, Margin = new Thickness(0, 0, 18, 0) };
            string k = id;
            rb.Checked += (_, _) => { _histFilter = k; FillHistory(); };
            tabs.Children.Add(rb);
        }
        bar.Children.Add(tabs);
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
        _histCount = new TextBlock { Foreground = Ui.R("Faint"), FontSize = Ui.Caption, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_histCount, Dock.Top); dock.Children.Add(_histCount);
        _histList = new VList();
        var card = new Border { Child = _histList, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) };
        dock.Children.Add(card);
        CancellationTokenSource? typing = null;
        find.TextChanged += async (_, _) =>
        {
            typing?.Cancel(); typing = new(); var ct = typing.Token;
            try { await Task.Delay(250, ct); } catch { return; }
            _histFind = find.Text; FillHistory();
        };
        ShowPage("History", _settings.KeepHistory ? "What you searched, opened, viewed and downloaded. Click a line to go back to it." : "History is turned off in Settings, so nothing new is added.", dock);
        FillHistory();
    }

    private void FillHistory()
    {
        if (_histList is null) return;
        var kinds = HistoryFilters.First(f => f.id == _histFilter).kinds;
        string find = _histFind;
        Task.Run(() => _db.History(kinds, find, 5000)).ContinueWith(t =>
        {
            if (t.Exception is not null || _histList is null) return;
            var rows = new List<object>();
            DateTime? day = null;
            foreach (var h in t.Result)
            {
                var d = h.At.ToLocalTime().Date;
                if (day != d) { rows.Add(d); day = d; }
                rows.Add(h);
            }
            _histCount!.Text = t.Result.Count == 0 ? "" : t.Result.Count >= 5000 ? "The newest 5,000" : Human.Count(t.Result.Count, "line", "lines");
            _histList.Set(rows.Count > 0 ? rows : new List<object> { "empty" }, HistoryRow);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private FrameworkElement HistoryRow(object o)
    {
        if (o is string) return new TextBlock { Text = "Nothing here yet.", Foreground = Ui.R("Faint"), Margin = new Thickness(10, 12, 10, 12) };
        if (o is DateTime d)
        {
            string label = d == DateTime.Today ? "Today" : d == DateTime.Today.AddDays(-1) ? "Yesterday" : d.ToString(d.Year == DateTime.Today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy");
            var l = Ui.Label(label); l.Margin = new Thickness(10, 14, 10, 6);
            return l;
        }
        var h = (HistoryEntry)o;
        var row = new DockPanel { Height = 52 };
        var time = new TextBlock { Text = h.At.ToLocalTime().ToString("HH:mm"), Foreground = Ui.R("Faint"), Width = 52, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        DockPanel.SetDock(time, Dock.Left); row.Children.Add(time);
        var (glyph, kind) = h.Kind switch
        {
            HistoryKind.Search => ("\uE721", "Search"), HistoryKind.SavedTag => ("\uE8EC", "Saved tag"), HistoryKind.Viewed => ("\uE7B3", "Viewed"),
            HistoryKind.Download => ("\uE896", "Downloaded"), HistoryKind.QueueDownload => ("\uE896", "Downloaded from a queue"), HistoryKind.Queued => ("\uE710", "Added to a queue"),
            HistoryKind.Favourite => ("\uEB51", "Favourited"), HistoryKind.Unfavourite => ("\uEB52", "Removed from favourites"), _ => ("\uE81C", ""),
        };
        // a picture's thumbnail, or the kind's icon
        var pic = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(4), Background = Ui.R("Raised"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        if (h.Post is { } post)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            pic.Child = img;
            var ct = CancellationToken.None;
            _ = Task.Run(async () =>
            {
                try
                {
                    var f = await _previews.GetAsync(post, ct);
                    var bmp = f is null ? null : Thumbs.Decode(f, 96);
                    if (bmp is not null) _ = Dispatcher.BeginInvoke(() => img.Source = bmp);
                }
                catch { }
            });
        }
        else pic.Child = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 15, Foreground = Ui.R("Sec"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(pic, Dock.Left); row.Children.Add(pic);
        // the actions on the right
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (h.Data.Length > 0 && (h.Kind is HistoryKind.Download or HistoryKind.QueueDownload))
            acts.Children.Add(Ui.IconBtn("\uE838", () => { if (File.Exists(h.Data)) ShowInExplorer(h.Data); else Toast("That file isn't there any more.", true); }, "Show the file"));
        if (h.Post is { } fp && _marks.Favourited(fp))
            acts.Children.Add(Ui.IconBtn("\uEB52", () => _ = Unfavourite(new() { fp }).ContinueWith(_ => FillHistory(), TaskScheduler.FromCurrentSynchronizationContext()), "Remove from your favourites on " + Sites.Name(fp.Site)));
        else if (h.Post is { } np && h.Kind == HistoryKind.Unfavourite && _sites[np.Site].CanFavourite)
            acts.Children.Add(Ui.IconBtn("\uEB51", () => _ = FavouriteAsync(new() { np }).ContinueWith(_ => FillHistory(), TaskScheduler.FromCurrentSynchronizationContext()), "Favourite it again on " + Sites.Name(np.Site)));
        if (h.Post is { } pp) acts.Children.Add(Ui.IconBtn("\uE774", () => OpenPath(pp.PageUrl), "Open on " + Sites.Name(pp.Site)));
        acts.Children.Add(Ui.IconBtn("\uE711", () => { long id = h.Id; Task.Run(() => _db.DeleteHistory(id)).ContinueWith(_ => FillHistory(), TaskScheduler.FromCurrentSynchronizationContext()); }, "Remove from the history"));
        DockPanel.SetDock(acts, Dock.Right); row.Children.Add(acts);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = h.Title, TextTrimming = TextTrimming.CharacterEllipsis });
        string detail = kind + (h.Detail.Length > 0 ? "  ·  " + h.Detail : "") + (h.Post is { } p2 && h.Kind != HistoryKind.Viewed ? $"  ·  {Sites.Name(p2.Site)} #{p2.Id}" : "");
        text.Children.Add(new TextBlock { Text = detail, Foreground = Ui.R("Faint"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(text);
        var b = new Border { Child = row, Padding = new Thickness(10, 0, 6, 0), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Click: open it again · Middle-click or Ctrl+click: in a new tab" };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && FindParent<Button>(src) is not null) return;
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
            OpenHistory(h, WantsNewTab(e));
            e.Handled = true;
        };
        return b;
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var x = d; x is not null; x = VisualTreeHelper.GetParent(x) ?? LogicalTreeHelper.GetParent(x)) if (x is T t) return t;
        return null;
    }

    private void OpenHistory(HistoryEntry h, bool newTab)
    {
        switch (h.Kind)
        {
            case HistoryKind.Search: RunSearch(h.Title, newTab); break;
            case HistoryKind.SavedTag:
                if (long.TryParse(h.Key, out long id) && _searches.FirstOrDefault(s => s.Id == id) is { } s) OpenSaved(s, newTab);
                else Toast("That saved tag has been deleted.", true);
                break;
            default:
                if (h.Post is { } p) OpenPostsInViewer(new List<Post> { p }, p, h.Title, newTab);
                break;
        }
    }

    private void ClearHistory()
    {
        var f = HistoryFilters.First(x => x.id == _histFilter);
        bool all = f.kinds.Length == 0;
        if (!Dialog.Ask(this, all ? "Clear all the history?" : $"Clear the history of {f.label.ToLowerInvariant()}?", "It's forgotten here only: saved tags, queues, downloaded files and favourites stay as they are.", "Clear history", true)) return;
        var kinds = f.kinds;
        Task.Run(() => _db.ClearHistory(kinds)).ContinueWith(_ => FillHistory(), TaskScheduler.FromCurrentSynchronizationContext());
    }
}
