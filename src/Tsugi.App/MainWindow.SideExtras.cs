using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// The sidebar's extras: folding Collections and Saved tags away, narrowing the saved tags to one collection (the funnel
/// button, and automatically when a collection is opened), hiding saved tags from All saved tags, and the two big windows
/// (collections beside their saved tags; every saved tag to sort, filter and pick from).
/// </summary>
public partial class MainWindow
{
    // ---- folding ----

    private void OnToggleCollections(object s, RoutedEventArgs e) { _settings.SideCollectionsOpen = !_settings.SideCollectionsOpen; _settings.Save(); ApplySideFolding(); }
    private void OnToggleTags(object s, RoutedEventArgs e) { _settings.SideTagsOpen = !_settings.SideTagsOpen; _settings.Save(); ApplySideFolding(); }

    private void ApplySideFolding()
    {
        CollectionsBox.Visibility = _settings.SideCollectionsOpen ? Visibility.Visible : Visibility.Collapsed;
        CollectionsChevron.Text = _settings.SideCollectionsOpen ? "\uE70D" : "\uE76C";
        TagsTools.Visibility = SideList.Visibility = _settings.SideTagsOpen ? Visibility.Visible : Visibility.Collapsed;
        TagsChevron.Text = _settings.SideTagsOpen ? "\uE70D" : "\uE76C";
        // with the saved tags folded away the collections can use the room
        CollectionsBox.MaxHeight = _settings.SideTagsOpen ? 260 : double.PositiveInfinity;
    }

    // ---- the sidebar's collection filter ----

    private void SetSideCat(long id)
    {
        if (_settings.SideCollection == id) return;
        _settings.SideCollection = id; _settings.Save();
        if (id != 0 && !_settings.SideTagsOpen) { _settings.SideTagsOpen = true; ApplySideFolding(); }
        BuildSide();
    }

    private void OnClearSideCat(object s, RoutedEventArgs e) => SetSideCat(0);

    private void UpdateSideCatChip()
    {
        var c = _categories.FirstOrDefault(x => x.Id == _settings.SideCollection);
        if (c is null && _settings.SideCollection != 0) { _settings.SideCollection = 0; _settings.Save(); }
        SideCatChip.Visibility = c is null ? Visibility.Collapsed : Visibility.Visible;
        if (c is null) return;
        SideCatName.Text = c.Name;
        SideCatDot.Fill = Ui.Brush(c.Colour);
        SideCatChip.ToolTip = $"Showing only the saved tags in {c.Name}. × shows them all again.";
    }

    private void OnSideCatPick(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var all = new MenuItem { Header = "Every saved tag", IsCheckable = true, IsChecked = _settings.SideCollection == 0 };
        all.Click += (_, _) => SetSideCat(0);
        menu.Items.Add(all);
        var none = new MenuItem { Header = "Hidden from All saved tags", IsCheckable = true, IsChecked = _settings.SideCollection == -1 };
        none.Click += (_, _) => SetSideCat(-1);
        if (_searches.Any(x => x.HideFromAll)) menu.Items.Add(none);
        if (_categories.Count > 0) menu.Items.Add(new Separator());
        foreach (var c in _categories)
        {
            var mi = new MenuItem { Header = $"{c.Name}  ({_searches.Count(x => x.Categories.Contains(c.Id)):N0})", IsCheckable = true, IsChecked = _settings.SideCollection == c.Id, Icon = new Ellipse { Width = 8, Height = 8, Fill = Ui.Brush(c.Colour) } };
            var cc = c;
            mi.Click += (_, _) => SetSideCat(cc.Id);
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = SideCatBtn; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }

    /// <summary>Saved tags the sidebar shows for its collection filter (-1: those hidden from All).</summary>
    private bool InSideCat(SavedSearch s) => _settings.SideCollection switch { 0 => true, -1 => s.HideFromAll, long c => s.Categories.Contains(c) };

    // ---- hiding from All saved tags ----

    private void SetHiddenFromAll(IEnumerable<SavedSearch> tags, bool hide)
    {
        var list = tags.Where(t => t.HideFromAll != hide).ToList();
        if (list.Count == 0) return;
        foreach (var t in list) { t.HideFromAll = hide; _db.SaveSearch(t); }
        RefreshSearches();
        if (_current is { IsAll: true } v)
        {
            v.SearchIds = _searches.Where(x => !x.HideFromAll).Select(x => x.Id).ToList();
            Reload(keepPosition: true);
        }
        string names = string.Join(", ", list.Take(3).Select(t => t.Name)) + (list.Count > 3 ? $" and {list.Count - 3} more" : "");
        Toast(hide ? $"{names} won't show in All saved tags (they're still in the list and their collections). Right-click to show again." : $"{names} show in All saved tags again.");
    }

    // ---- saving a new saved tag: its name and collections first ----

    /// <summary>One step before anything is fetched: the new saved tag's name and the collections it goes in (with a way to make
    /// a new collection). Null if cancelled.</summary>
    private (string name, HashSet<long> cats)? AskNewSavedTag(string text, string suggested)
    {
        var panel = new StackPanel { Width = 500 };
        panel.Children.Add(Ui.Note(text));
        var box = new TextBox { Text = suggested, Height = 36, Margin = new Thickness(0, 6, 0, 4) };
        panel.Children.Add(box);
        var err = new TextBlock { Foreground = Ui.R("Danger"), FontSize = Ui.Caption, Visibility = Visibility.Collapsed };
        panel.Children.Add(err);
        panel.Children.Add(new TextBlock { Text = "Collections", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) });
        var cats = new HashSet<long>();
        if (_settings.SideCollection > 0) cats.Add(_settings.SideCollection);   // the collection you're looking at, ticked to start with
        var wrap = new WrapPanel();
        var scroll = new ScrollViewer { Content = wrap, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(scroll);
        void Fill()
        {
            wrap.Children.Clear();
            foreach (var c in _categories)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Ui.Brush(c.Colour), Margin = new Thickness(0, 1, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = c.Name });
                var cb = new CheckBox { Content = sp, IsChecked = cats.Contains(c.Id), Margin = new Thickness(0, 0, 16, 8) };
                long id = c.Id;
                cb.Checked += (_, _) => cats.Add(id); cb.Unchecked += (_, _) => cats.Remove(id);
                wrap.Children.Add(cb);
            }
            if (_categories.Count == 0) wrap.Children.Add(Ui.Note("No collections yet."));
        }
        Fill();
        var nc = Ui.Btn("New collection…", () => { if (NewCategory() is { } c) { cats.Add(c.Id); RefreshSearches(); Fill(); } }, "Ghost");
        nc.HorizontalAlignment = HorizontalAlignment.Left; nc.Margin = new Thickness(-10, 4, 0, 0);
        panel.Children.Add(nc);
        string? Check(string t) => t.Trim().Length == 0 ? "Give it a name." : _searches.Any(x => x.Name.Equals(t.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There's already a saved tag with that name." : null;
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        bool ok = Dialog.Custom(this, "Save as tag", panel, "Save tag", "Cancel", () =>
        {
            if (Check(box.Text) is { } msg) { err.Text = msg; err.Visibility = Visibility.Visible; box.Focus(); return false; }
            return true;
        });
        return ok ? (box.Text.Trim(), cats) : null;
    }

    // ---- the big windows ----

    private void OnExpandCollections(object s, RoutedEventArgs e) => CollectionsWindow(_categories.FirstOrDefault(c => c.Id == (_current?.CategoryId ?? _settings.SideCollection))?.Id);
    private void OnExpandTags(object s, RoutedEventArgs e) => TagsWindow(_settings.SideCollection > 0 ? _settings.SideCollection : null);

    private Window BigWindow(string title, FrameworkElement content)
    {
        var w = new Window
        {
            Title = title, Owner = this, Width = Math.Min(1180, ActualWidth - 80), Height = Math.Min(780, ActualHeight - 80), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanResizeWithGrip, ShowInTaskbar = false, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line2"), BorderThickness = new Thickness(1),
            FontFamily = FontFamily, Foreground = Ui.R("Text"),
        };
        var head = new DockPanel { Margin = new Thickness(26, 18, 14, 12) };
        var close = Ui.IconBtn("\uE711", () => w.Close(), "Close (Esc)");
        DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        head.Children.Add(new TextBlock { Text = title, FontFamily = (FontFamily)FindResource("HeadFont"), FontSize = 24, VerticalAlignment = VerticalAlignment.Center });
        head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { w.DragMove(); } catch { } };
        var dock = new DockPanel();
        DockPanel.SetDock(head, Dock.Top); dock.Children.Add(head);
        content.Margin = new Thickness(26, 0, 26, 22);
        dock.Children.Add(content);
        w.Content = dock;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { w.Close(); e.Handled = true; } };
        Ui.Round(w);
        return w;
    }

    /// <summary>A saved tag as a row in the big windows: name, its collections' dots, posts and new posts. Click opens it
    /// (middle-click or Ctrl+click: in a new tab, keeping the window open).</summary>
    private FrameworkElement BigTagRow(SavedSearch s, Window w, long? fromCollection)
    {
        var row = new DockPanel { Height = 36 };
        var fresh = _newCache.GetValueOrDefault(s.Id);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (fresh > 0) right.Children.Add(new Border { Background = Ui.R("Accent"), CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 0, 0, 0), Child = new TextBlock { Text = $"{fresh:N0} new", FontSize = 11.5, Foreground = Ui.R("OnAccent") } });
        right.Children.Add(new TextBlock { Text = s.LiveOnly ? "live" : _countCache.GetValueOrDefault(s.Id).ToString("N0"), Foreground = Ui.R("Faint"), Width = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Width = 26 };
        foreach (var c in _categories.Where(c => s.Categories.Contains(c.Id)).Take(3)) dots.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Ui.Brush(c.Colour), Margin = new Thickness(0, 0, 2, 0) });
        DockPanel.SetDock(dots, Dock.Left); row.Children.Add(dots);
        var name = new TextBlock { Text = s.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (s.HideFromAll) { name.Foreground = Ui.R("Sec"); name.ToolTip = "Hidden from All saved tags"; }
        row.Children.Add(name);
        var b = new Border { Child = row, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            ToolTip = (_categories.Where(c => s.Categories.Contains(c.Id)).Select(c => c.Name).ToList() is { Count: > 0 } cn ? "In " + string.Join(", ", cn) : "In no collection") + "\nClick: open · Middle-click or Ctrl+click: open in a new tab · Right-click: more" };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Right) { SearchMenu(b, s); e.Handled = true; return; }
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
            e.Handled = true;
            bool nt = WantsNewTab(e);
            if (fromCollection is long fc) SetSideCat(fc);
            OpenSaved(s, nt);
            if (!nt) w.Close();
        };
        return b;
    }

    /// <summary>Collections on the left; the chosen one's saved tags on the right, with a button to open the whole collection.</summary>
    private void CollectionsWindow(long? start)
    {
        long? chosen = start ?? _categories.FirstOrDefault()?.Id;
        string find = "";
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new VList();
        var leftBox = new Border { Child = left, Background = Ui.R("Ground"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) };
        grid.Children.Add(leftBox);
        var right = new DockPanel();
        var rhead = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var openBtn = Ui.Btn("Open", () => { }, "Primary");
        DockPanel.SetDock(openBtn, Dock.Right); rhead.Children.Add(openBtn);
        var findBox = new TextBox { Width = 220, Padding = new Thickness(30, 0, 10, 0), Margin = new Thickness(0, 0, 10, 0) };
        var findWrap = new Grid();
        findWrap.Children.Add(Ui.WithHint(findBox, "Find…"));
        findWrap.Children.Add(new TextBlock { Text = "\uE721", FontFamily = Ui.Icons, FontSize = 12, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0), IsHitTestVisible = false });
        DockPanel.SetDock(findWrap, Dock.Right); rhead.Children.Add(findWrap);
        var rtitle = new TextBlock { FontFamily = (FontFamily)FindResource("HeadFont"), FontSize = 20, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        rhead.Children.Add(rtitle);
        DockPanel.SetDock(rhead, Dock.Top); right.Children.Add(rhead);
        var rlist = new VList();
        right.Children.Add(new Border { Child = rlist, Background = Ui.R("Ground"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) });
        Grid.SetColumn(right, 2); grid.Children.Add(right);
        var w = BigWindow("Collections", grid);

        void Fill()
        {
            left.Set(_categories.ToList(), c =>
            {
                var row = new DockPanel { Height = 40 };
                var n = new TextBlock { Text = _searches.Count(s => s.Categories.Contains(c.Id)).ToString("N0"), Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(n, Dock.Right); row.Children.Add(n);
                var dot = new Ellipse { Width = 9, Height = 9, Fill = Ui.Brush(c.Colour), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
                bool on = c.Id == chosen;
                row.Children.Add(new TextBlock { Text = c.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ui.R("Accent") : Ui.R("Text") });
                var b = new Border { Child = row, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Background = on ? Ui.R("Raised") : Brushes.Transparent, Cursor = Cursors.Hand,
                    ToolTip = "Click: show its saved tags · Double-click: open the collection · Middle-click: open it in a new tab" };
                b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
                b.MouseLeave += (_, _) => b.Background = on ? Ui.R("Raised") : Brushes.Transparent;
                b.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { OpenCategory(c); w.Close(); e.Handled = true; } };
                b.MouseUp += (_, e) =>
                {
                    if (e.ChangedButton == MouseButton.Middle) { OpenCategory(c, true); e.Handled = true; return; }
                    if (e.ChangedButton == MouseButton.Right) { CategoryMenu(b, c); e.Handled = true; return; }
                    if (e.ChangedButton != MouseButton.Left) return;
                    chosen = c.Id; Fill();
                };
                return b;
            });
            var cat = _categories.FirstOrDefault(c => c.Id == chosen);
            rtitle.Text = cat?.Name ?? "No collections yet";
            openBtn.Visibility = cat is null ? Visibility.Collapsed : Visibility.Visible;
            openBtn.Content = cat is null ? "" : $"Open {cat.Name}";
            var tags = cat is null ? new List<SavedSearch>() : _searches.Where(s => s.Categories.Contains(cat.Id))
                .Where(s => find.Length == 0 || s.Name.Contains(find, StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            rlist.Set(tags.Count == 0 ? new List<object> { "none" } : tags.Cast<object>().ToList(), o => o is SavedSearch s ? BigTagRow(s, w, cat?.Id) : Ui.Note(cat is null ? "Make a collection with + beside COLLECTIONS." : "No saved tags here."));
        }
        openBtn.Click += (_, _) => { if (_categories.FirstOrDefault(c => c.Id == chosen) is { } c) { OpenCategory(c); w.Close(); } };
        findBox.TextChanged += (_, _) => { find = findBox.Text.Trim(); Fill(); };
        Fill();
        w.Show();
    }

    /// <summary>Every saved tag: the collections along the top to narrow them, a find box, sorts and filters.</summary>
    private void TagsWindow(long? start)
    {
        long? cat = start;
        string find = "", sort = "Name", show = "All";
        var dock = new DockPanel();
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(chips, Dock.Top); dock.Children.Add(chips);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var count = new TextBlock { Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        var findBox = new TextBox { Width = 280, Padding = new Thickness(30, 0, 10, 0) };
        var findWrap = new Grid();
        findWrap.Children.Add(Ui.WithHint(findBox, "Find a saved tag…"));
        findWrap.Children.Add(new TextBlock { Text = "\uE721", FontFamily = Ui.Icons, FontSize = 12, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0), IsHitTestVisible = false });
        DockPanel.SetDock(findWrap, Dock.Left); bar.Children.Add(findWrap);
        var sortBtn = new Button { Style = Ui.S("Link"), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var showBtn = new Button { Style = Ui.S("Link"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(sortBtn, Dock.Left); bar.Children.Add(sortBtn);
        DockPanel.SetDock(showBtn, Dock.Left); bar.Children.Add(showBtn);
        bar.Children.Add(count);
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
        var list = new VList();
        dock.Children.Add(new Border { Child = list, Background = Ui.R("Ground"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) });
        var w = BigWindow("Saved tags", dock);

        void Fill()
        {
            chips.Children.Clear();
            void Chip(string label, long? id, string? colour)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                if (colour is not null) sp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Ui.Brush(colour), Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = label });
                var rb = new RadioButton { Content = sp, Style = Ui.S("Tab"), GroupName = "bigcats", IsChecked = cat == id, Margin = new Thickness(0, 0, 8, 8) };
                rb.Checked += (_, _) => { cat = id; Fill(); };
                chips.Children.Add(rb);
            }
            Chip($"Every saved tag ({_searches.Count:N0})", null, null);
            foreach (var c in _categories) Chip($"{c.Name} ({_searches.Count(s => s.Categories.Contains(c.Id)):N0})", c.Id, c.Colour);
            sortBtn.Content = "Sort: " + sort + " ▾";
            showBtn.Content = "Show: " + show + " ▾";
            var tags = _searches.Where(s => cat is null || s.Categories.Contains(cat.Value))
                .Where(s => find.Length == 0 || s.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || s.Queries.Values.SelectMany(x => x).Any(x => x.Contains(find, StringComparison.OrdinalIgnoreCase)))
                .Where(s => show switch
                {
                    "With new posts" => _newCache.GetValueOrDefault(s.Id) > 0,
                    "In no collection" => s.Categories.Count == 0,
                    "Hidden from All" => s.HideFromAll,
                    "Live only" => s.LiveOnly,
                    "Pinned" => s.Pinned,
                    _ => true,
                });
            tags = sort switch
            {
                "Most posts" => tags.OrderByDescending(s => _countCache.GetValueOrDefault(s.Id)),
                "Fewest posts" => tags.OrderBy(s => _countCache.GetValueOrDefault(s.Id)),
                "Most new" => tags.OrderByDescending(s => _newCache.GetValueOrDefault(s.Id)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
                "Recently saved" => tags.OrderByDescending(s => s.CreatedUtc),
                _ => tags.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            };
            var l = tags.ToList();
            count.Text = $"{l.Count:N0} of {_searches.Count:N0}";
            list.Set(l.Count == 0 ? new List<object> { "none" } : l.Cast<object>().ToList(), o => o is SavedSearch s ? BigTagRow(s, w, cat) : Ui.Note("No saved tags match."));
        }
        void Menu(Button anchor, string[] options, string current, Action<string> pick)
        {
            var m = new ContextMenu();
            foreach (var o in options) { var mi = new MenuItem { Header = o, IsCheckable = true, IsChecked = o == current }; string oo = o; mi.Click += (_, _) => { pick(oo); Fill(); }; m.Items.Add(mi); }
            m.PlacementTarget = anchor; m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; m.IsOpen = true;
        }
        sortBtn.Click += (_, _) => Menu(sortBtn, new[] { "Name", "Most posts", "Fewest posts", "Most new", "Recently saved" }, sort, v => sort = v);
        showBtn.Click += (_, _) => Menu(showBtn, new[] { "All", "With new posts", "In no collection", "Hidden from All", "Live only", "Pinned" }, show, v => show = v);
        findBox.TextChanged += (_, _) => { find = findBox.Text.Trim(); Fill(); };
        Fill();
        w.Show();
        findBox.Focus();
    }
}
