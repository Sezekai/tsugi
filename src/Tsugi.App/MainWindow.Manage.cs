using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// Manage: collections on the left and saved tags on the right, each with tick boxes, so many can be changed at once:
/// delete collections; delete saved tags, add them to collections, take them out, or blend them. The saved tags can be narrowed
/// to one collection (or those in none) and by name.
/// </summary>
public partial class MainWindow
{
    private readonly HashSet<long> _mgCats = new(), _mgTags = new();
    private long? _mgFilter;                 // a collection's id; -1 = in no collection; -2 = the same tags as another; null = every saved tag
    private string _mgFind = "";
    private VList? _mgCatList, _mgTagList;
    private TextBlock? _mgTagCount, _mgCatCount;
    private StackPanel? _mgTagBar, _mgCatBar;

    private void OnManage(object s, RoutedEventArgs e) => ShowScreen("Manage");

    private void ShowManage()
    {
        var grid = new Grid { Margin = new Thickness(28, 0, 28, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        // collections
        var left = new DockPanel();
        var lhead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var newCat = Ui.Btn("New collection…", () => { if (NewCategory() is not null) { RefreshSearches(); FillManage(); } }, "Outline");
        DockPanel.SetDock(newCat, Dock.Right); lhead.Children.Add(newCat);
        lhead.Children.Add(new TextBlock { Text = "Collections", FontFamily = (FontFamily)FindResource("HeadFont"), FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(lhead, Dock.Top); left.Children.Add(lhead);
        _mgCatBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), MinHeight = 36 };
        DockPanel.SetDock(_mgCatBar, Dock.Top); left.Children.Add(_mgCatBar);
        _mgCatCount = new TextBlock { Foreground = Ui.R("Faint"), FontSize = Ui.Caption, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_mgCatCount, Dock.Top); left.Children.Add(_mgCatCount);
        _mgCatList = new VList();
        left.Children.Add(new Border { Child = _mgCatList, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) });
        grid.Children.Add(left);

        // saved tags
        var right = new DockPanel();
        var rhead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var find = new TextBox { Text = _mgFind, Width = 260, Padding = new Thickness(30, 0, 10, 0), ToolTip = "Find saved tags by name or search" };
        var findWrap = new Grid();
        findWrap.Children.Add(Ui.WithHint(find, "Find…"));
        findWrap.Children.Add(new TextBlock { Text = "\uE721", FontFamily = Ui.Icons, FontSize = 12, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 1, 0, 0), IsHitTestVisible = false });
        find.TextChanged += (_, _) => { _mgFind = find.Text.Trim(); FillManage(); };
        DockPanel.SetDock(findWrap, Dock.Right); rhead.Children.Add(findWrap);
        rhead.Children.Add(new TextBlock { Text = "Saved tags", FontFamily = (FontFamily)FindResource("HeadFont"), FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(rhead, Dock.Top); right.Children.Add(rhead);
        _mgTagBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), MinHeight = 36 };
        DockPanel.SetDock(_mgTagBar, Dock.Top); right.Children.Add(_mgTagBar);
        _mgTagCount = new TextBlock { Foreground = Ui.R("Faint"), FontSize = Ui.Caption, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_mgTagCount, Dock.Top); right.Children.Add(_mgTagCount);
        _mgTagList = new VList();
        right.Children.Add(new Border { Child = _mgTagList, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(6) });
        Grid.SetColumn(right, 2); grid.Children.Add(right);

        ShowPage("Manage", "Tick collections or saved tags, then change them all at once.", grid);
        FillManage();
    }

    private static string TagKey(SavedSearch s) => string.Join(" ", s.CanonicalTags().OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>Saved tags with the same tags as another, grouped; the first of each group is the one to keep (no "(2)" on its
    /// name, the oldest).</summary>
    private List<List<SavedSearch>> DuplicateGroups() => _searches.Where(s => s.CanonicalTags().Count > 0).GroupBy(TagKey).Where(g => g.Count() > 1)
        .Select(g => g.OrderBy(x => System.Text.RegularExpressions.Regex.IsMatch(x.Name, @" \(\d+\)$") ? 1 : 0).ThenBy(x => x.CreatedUtc).ThenBy(x => x.Id).ToList()).ToList();

    private IEnumerable<SavedSearch> ManagedTags()
    {
        if (_mgFilter == -2)
            return DuplicateGroups().OrderBy(g => g[0].Name, StringComparer.OrdinalIgnoreCase).SelectMany(g => g)
                .Where(s => _mgFind.Length == 0 || s.Name.Contains(_mgFind, StringComparison.OrdinalIgnoreCase));
        return ManagedTagsPlain();
    }

    private IEnumerable<SavedSearch> ManagedTagsPlain() => _searches
        .Where(s => _mgFilter is null || (_mgFilter == -1 ? s.Categories.Count == 0 : s.Categories.Contains(_mgFilter.Value)))
        .Where(s => _mgFind.Length == 0 || s.Name.Contains(_mgFind, StringComparison.OrdinalIgnoreCase) || s.Queries.Values.SelectMany(x => x).Any(x => x.Contains(_mgFind, StringComparison.OrdinalIgnoreCase)))
        .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase);

    private void FillManage()
    {
        if (_mgCatList is null || _mgTagList is null) return;
        _mgCats.IntersectWith(_categories.Select(c => c.Id));
        _mgTags.IntersectWith(_searches.Select(s => s.Id));

        // collections: "every saved tag" and "in no collection" as filters, then each collection
        int dupCount = DuplicateGroups().Sum(g => g.Count);
        var catRows = new List<object> { "all", "none" };
        if (dupCount > 0 || _mgFilter == -2) catRows.Add("dups");
        catRows.AddRange(_categories);
        _mgCatList.Set(catRows, o => o switch
        {
            "all" => FilterRow("Every saved tag", _searches.Count, _mgFilter is null, () => { _mgFilter = null; FillManage(); }),
            "none" => FilterRow("In no collection", _searches.Count(s => s.Categories.Count == 0), _mgFilter == -1, () => { _mgFilter = -1; FillManage(); }),
            "dups" => FilterRow("Same tags as another", dupCount, _mgFilter == -2, () => { _mgFilter = -2; FillManage(); }),
            Category c => CatRow(c),
            _ => new Border(),
        });
        _mgCatCount!.Text = Human.Count(_categories.Count, "collection", "collections") + (_mgCats.Count > 0 ? $" · {_mgCats.Count:N0} ticked" : "") + " · click a name to show its saved tags";

        var tags = ManagedTags().ToList();
        _mgTagList.Set(tags.Count == 0 ? new List<object> { "empty" } : tags.Cast<object>().ToList(), o => o is SavedSearch s ? TagRow(s) : Ui.Note("No saved tags here."));
        string where = _mgFilter is null ? "" : _mgFilter == -1 ? " in no collection" : _mgFilter == -2 ? " with the same tags as another (each first one is the one to keep)" : $" in {_categories.FirstOrDefault(c => c.Id == _mgFilter)?.Name}";
        _mgTagCount!.Text = $"{tags.Count:N0} saved tags{where}" + (_mgTags.Count > 0 ? $" · {_mgTags.Count:N0} ticked" : "");
        BuildManageBars(tags);
    }

    private void BuildManageBars(List<SavedSearch> shownTags)
    {
        _mgCatBar!.Children.Clear();
        void CatBtn(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(0, 0, 6, 0); _mgCatBar.Children.Add(b); }
        CatBtn(_mgCats.Count == _categories.Count && _categories.Count > 0 ? "Untick all" : "Tick all", () => { if (_mgCats.Count == _categories.Count) _mgCats.Clear(); else _mgCats.UnionWith(_categories.Select(c => c.Id)); FillManage(); }, "Ghost");
        if (_mgCats.Count > 0)
        {
            CatBtn($"Delete {_mgCats.Count:N0}…", DeleteTickedCollections, "DangerGhost", "Their saved tags stay; they're only taken out of these collections");
            CatBtn("Tick their saved tags", () => { _mgTags.UnionWith(_searches.Where(s => s.Categories.Any(_mgCats.Contains)).Select(s => s.Id)); FillManage(); }, "Ghost");
        }

        _mgTagBar!.Children.Clear();
        void TagBtn(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(0, 0, 6, 0); _mgTagBar.Children.Add(b); }
        bool allShown = shownTags.Count > 0 && shownTags.All(s => _mgTags.Contains(s.Id));
        TagBtn("Find similar…", () => OnFindSimilar(this, new RoutedEventArgs()), "Ghost", "Saved tags that look like the same search (spelling, sites), to merge or delete");
        TagBtn(allShown ? "Untick these" : "Tick all shown", () => { if (allShown) _mgTags.ExceptWith(shownTags.Select(s => s.Id)); else _mgTags.UnionWith(shownTags.Select(s => s.Id)); FillManage(); }, "Ghost");
        if (_mgFilter == -2)
        {
            TagBtn("Go through them…", ReviewDuplicates, "Outline", "One group at a time: choose which to keep. Nothing is deleted until you've been through them all or stop.");
            TagBtn("Tick the copies", () =>
            {
                foreach (var g in DuplicateGroups()) _mgTags.UnionWith(g.Skip(1).Select(x => x.Id));
                FillManage();
            }, "Ghost", "Ticks every copy, leaving the first of each (no number on its name, the oldest). Delete them and their collections join the one kept.");
        }
        if (_mgTags.Count == 0) return;
        TagBtn("Add to collection ▾", () => CollectionPicker(_mgTagBar.Children[^1] as FrameworkElement, add: true), "Outline", "Put the ticked saved tags in a collection (they stay in their others)");
        TagBtn("Take out of ▾", () => CollectionPicker(_mgTagBar.Children[^1] as FrameworkElement, add: false), "Outline", "Take the ticked saved tags out of a collection");
        TagBtn("Open together", () => OpenMany(_mgTags.ToList()), "Ghost", "Blend the ticked saved tags in one view");
        TagBtn($"Delete {_mgTags.Count:N0}…", DeleteTickedTags, "DangerGhost");
        TagBtn("Untick", () => { _mgTags.Clear(); FillManage(); }, "Ghost");
    }

    private void CollectionPicker(FrameworkElement? anchor, bool add)
    {
        var menu = new ContextMenu();
        var ticked = _searches.Where(s => _mgTags.Contains(s.Id)).ToList();
        foreach (var c in _categories)
        {
            int inIt = ticked.Count(s => s.Categories.Contains(c.Id));
            if (!add && inIt == 0) continue;
            var cc = c;
            var mi = new MenuItem { Header = $"{c.Name}  ({(add ? ticked.Count - inIt : inIt):N0})" };
            mi.Icon = new Ellipse { Width = 8, Height = 8, Fill = Ui.Brush(c.Colour) };
            mi.Click += (_, _) => ChangeCollection(ticked, cc, add);
            menu.Items.Add(mi);
        }
        if (add)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var nc = new MenuItem { Header = "New collection…" };
            nc.Click += (_, _) => { if (NewCategory() is { } c) ChangeCollection(ticked, c, true); };
            menu.Items.Add(nc);
        }
        if (menu.Items.Count == 0) { Toast("None of the ticked saved tags are in a collection."); return; }
        menu.PlacementTarget = anchor; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true;
    }

    private void ChangeCollection(List<SavedSearch> tags, Category c, bool add)
    {
        int n = 0;
        foreach (var s in tags)
        {
            bool changed = add ? !s.Categories.Contains(c.Id) : s.Categories.Contains(c.Id);
            if (!changed) continue;
            if (add) s.Categories.Add(c.Id); else s.Categories.Remove(c.Id);
            _db.SaveSearch(s); n++;
        }
        RefreshSearches(); FillManage();
        Toast(add ? $"{n:N0} added to {c.Name}." : $"{n:N0} taken out of {c.Name}.");
    }

    /// <summary>The saved tags with the same tags as another, a group at a time (the cleaning up happens at the end).</summary>
    private void ReviewDuplicates()
    {
        var groups = DuplicateGroups();
        if (groups.Count == 0) { Toast("No saved tags have the same tags as another."); return; }
        ReviewSimilar(groups.Select(g => (g.Cast<object>().ToList(), g.Skip(1).Select(x => ((object)g[0], (object)x, SimilarWhy.SameTags)).ToList())).ToList(),
            o => o is SavedSearch x ? $"{x.Name}  ·  {_countCache.GetValueOrDefault(x.Id):N0} posts" + (_categories.Where(c => x.Categories.Contains(c.Id)).Select(c => c.Name).ToList() is { Count: > 0 } cn ? "  ·  in " + string.Join(", ", cn) : "") : "",
            keep: (k, drop) =>
            {
                var t = (SavedSearch)k;
                foreach (var d in drop.Cast<SavedSearch>()) { t.Categories.UnionWith(d.Categories); _db.DeleteSearch(d.Id); }
                _db.SaveSearch(t);
            },
            merge: (k, drop) =>
            {
                var t = (SavedSearch)k;
                foreach (var d in drop.Cast<SavedSearch>()) { t.Categories.UnionWith(d.Categories); t.Pinned |= d.Pinned; _db.DeleteSearch(d.Id); }
                _db.SaveSearch(t);
            },
            done: () => { _mgTags.Clear(); RefreshSearches(); if (_screen == "Manage") FillManage(); });
    }

    private void DeleteTickedCollections()
    {
        var cats = _categories.Where(c => _mgCats.Contains(c.Id)).ToList();
        if (cats.Count == 0) return;
        string names = string.Join(", ", cats.Take(6).Select(c => c.Name)) + (cats.Count > 6 ? $" and {cats.Count - 6} more" : "");
        if (!Dialog.Ask(this, $"Delete {Human.Count(cats.Count, "collection", "collections")}?", names + ".\n\nTheir saved tags stay; they're only taken out of these collections.", "Delete", true)) return;
        var ids = cats.Select(c => c.Id).ToHashSet();
        foreach (var s in _searches.Where(s => s.Categories.RemoveWhere(ids.Contains) > 0).ToList()) _db.SaveSearch(s);
        foreach (var c in cats) _db.DeleteCategory(c.Id);
        AppLog.Info($"Collections deleted: {names}");
        if (_mgFilter is long f && ids.Contains(f)) _mgFilter = null;
        _mgCats.Clear();
        RefreshSearches(); FillManage();
        Toast($"Deleted {Human.Count(cats.Count, "collection", "collections")}.");
    }

    private void DeleteTickedTags()
    {
        var tags = _searches.Where(s => _mgTags.Contains(s.Id)).ToList();
        if (tags.Count == 0) return;
        string names = string.Join(", ", tags.Take(6).Select(s => s.Name)) + (tags.Count > 6 ? $" and {tags.Count - 6} more" : "");
        if (!Dialog.Ask(this, $"Delete {Human.Count(tags.Count, "saved tag", "saved tags")}?", names + ".\n\nTheir searches and Tsugi's index of their posts are forgotten. Nothing on the sites or on your PC changes, and downloaded files stay where they are.", "Delete", true)) return;
        // a copy's collections go to the saved tag with the same tags that stays
        var gone = tags.Select(t => t.Id).ToHashSet();
        foreach (var t in tags)
            if (_searches.FirstOrDefault(k => !gone.Contains(k.Id) && TagKey(k) == TagKey(t) && TagKey(t).Length > 0) is { } keep && t.Categories.Any(c => !keep.Categories.Contains(c)))
            { keep.Categories.UnionWith(t.Categories); _db.SaveSearch(keep); }
        foreach (var s in tags) _db.DeleteSearch(s.Id);
        AppLog.Info($"Saved tags deleted: {names}");
        _mgTags.Clear();
        RefreshSearches(); FillManage();
        if (_current?.SearchIds.Any(id => tags.Any(t => t.Id == id)) == true) OpenAll();
        Toast($"Deleted {Human.Count(tags.Count, "saved tag", "saved tags")}.");
    }

    private FrameworkElement FilterRow(string name, int count, bool on, Action pick)
    {
        var row = new DockPanel { Height = 38 };
        var n = new TextBlock { Text = count.ToString("N0"), Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        DockPanel.SetDock(n, Dock.Right); row.Children.Add(n);
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(34, 0, 0, 0), Foreground = on ? Ui.R("Accent") : Ui.R("Text") });
        return ManageRowShell(row, on, pick);
    }

    private FrameworkElement CatRow(Category c)
    {
        var row = new DockPanel { Height = 38 };
        var tick = new CheckBox { IsChecked = _mgCats.Contains(c.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "Tick" };
        tick.Click += (_, _) => { if (tick.IsChecked == true) _mgCats.Add(c.Id); else _mgCats.Remove(c.Id); FillManage(); };
        DockPanel.SetDock(tick, Dock.Left); row.Children.Add(tick);
        var dot = new Ellipse { Width = 9, Height = 9, Fill = Ui.Brush(c.Colour), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand, ToolTip = "Change its colour" };
        dot.MouseUp += (_, e) => { e.Handled = true; Ui.PickColour(dot, c.Colour, h => { c.Colour = h; _db.SaveCategory(c); RefreshSearches(); FillManage(); }); };
        DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
        var acts = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        acts.Children.Add(new TextBlock { Text = _searches.Count(s => s.Categories.Contains(c.Id)).ToString("N0"), Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) });
        acts.Children.Add(Ui.IconBtn("\uE8AC", () => { if (Ui.Ask(this, "Rename collection", "A new name:", c.Name, "Rename", t => t.Trim().Length == 0 ? "Give it a name." : null) is { } nn) { c.Name = nn.Trim(); _db.SaveCategory(c); RefreshSearches(); FillManage(); } }, "Rename"));
        DockPanel.SetDock(acts, Dock.Right); row.Children.Add(acts);
        bool on = _mgFilter == c.Id;
        row.Children.Add(new TextBlock { Text = c.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ui.R("Accent") : Ui.R("Text") });
        return ManageRowShell(row, on, () => { _mgFilter = c.Id; FillManage(); });
    }

    private FrameworkElement TagRow(SavedSearch s)
    {
        var row = new DockPanel { Height = 40 };
        var tick = new CheckBox { IsChecked = _mgTags.Contains(s.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        tick.Click += (_, _) => { if (tick.IsChecked == true) _mgTags.Add(s.Id); else _mgTags.Remove(s.Id); FillManage(); };
        DockPanel.SetDock(tick, Dock.Left); row.Children.Add(tick);
        // its collections, as coloured names
        var cats = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
        foreach (var c in _categories.Where(c => s.Categories.Contains(c.Id)))
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0) };
            chip.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Ui.Brush(c.Colour), Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            chip.Children.Add(new TextBlock { Text = c.Name, Foreground = Ui.R("Sec"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            cats.Children.Add(chip);
        }
        var n = new TextBlock { Text = _countCache.GetValueOrDefault(s.Id).ToString("N0"), Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Width = 64, TextAlignment = TextAlignment.Right, Margin = new Thickness(8, 0, 4, 0) };
        DockPanel.SetDock(n, Dock.Right); row.Children.Add(n);
        DockPanel.SetDock(cats, Dock.Right); row.Children.Add(cats);
        row.Children.Add(new TextBlock { Text = s.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        return ManageRowShell(row, false, () => { if (_mgTags.Contains(s.Id)) _mgTags.Remove(s.Id); else _mgTags.Add(s.Id); FillManage(); },
            open: e => OpenSaved(s, WantsNewTab(e)), tip: "Click: tick · Double-click: open · Middle-click: open in a new tab · Shift+click: tick everything from the last one");
    }

    private long _mgLastClicked = -1;

    private FrameworkElement ManageRowShell(FrameworkElement row, bool on, Action click, Action<MouseButtonEventArgs>? open = null, string? tip = null)
    {
        var b = new Border { Child = row, Padding = new Thickness(10, 0, 8, 0), CornerRadius = new CornerRadius(6), Background = on ? Ui.R("Raised") : Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = on ? Ui.R("Raised") : Brushes.Transparent;
        b.MouseUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && (FindParent<CheckBox>(src) is not null || FindParent<Button>(src) is not null)) return;
            if (e.ChangedButton == MouseButton.Middle && open is not null) { open(e); e.Handled = true; return; }
            if (e.ChangedButton != MouseButton.Left) return;
            e.Handled = true;
            click();
        };
        if (open is not null) b.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { open(e); e.Handled = true; } };
        return b;
    }
}
