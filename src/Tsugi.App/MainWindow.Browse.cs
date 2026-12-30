using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>What the Browse screen shows: a search (unsaved), one saved tag, several, a category, or all saved tags.</summary>
public sealed class ViewState
{
    public string Title = "";
    /// <summary>The search being edited (a draft of a saved tag, or a new search). Null for categories and "All".</summary>
    public SavedSearch? Draft;
    public List<long> SearchIds = new();
    public long? CategoryId;
    public bool IsAll;
    public FilterSet Filters = new();
    public List<SortLevel> Sort = new() { new SortLevel(SortKey.Posted, true) };
    public LiveFeed? Feed;
    public CancellationTokenSource Cts = new();
    public bool IsSingleSaved => Draft is { Id: > 0 } && SearchIds.Count == 1;
    /// <summary>all, category, many, saved, search, set, favourites.</summary>
    public string Kind = "";
    /// <summary>A set shown as it is (a pool, a parent and its children, one picture): no searching.</summary>
    public List<Entry>? Fixed;
    public string Subtitle = "";
    public string TabTitle => Draft is { Id: > 0 } d ? d.Name : Title;

    // what's loaded, kept while you're elsewhere so Back is instant
    public bool Loaded;
    /// <summary>Saved tags in this view finished indexing since it was read (a big view waits for "Show new posts").</summary>
    public bool NewWaiting;
    public List<Entry> All = new();
    public List<Post> Indexed = new();
    public Dictionary<string, List<long>> IndexedFrom = new();
    public Dictionary<string, long> IndexedAt = new();
    public BlendResult? Shown;
    public Dictionary<Site, int?> Counts = new();
    public Dictionary<Site, string> How = new();

    /// <summary>Lets go of the loaded posts (they're read again when you come back).</summary>
    public void Unload()
    {
        if (Fixed is not null) return;
        Loaded = false; All = new(); Indexed = new(); IndexedFrom = new(); IndexedAt = new(); Shown = null;
        Cts.Cancel(); Cts = new(); Feed = null;
    }
}

public partial class MainWindow
{
    private ViewState? _current;
    private List<SavedSearch> _searches = new();
    private List<Category> _categories = new();
    // the current view's loaded posts (each view keeps its own)
    private static readonly ViewState NoView = new();
    private List<Entry> _allEntries { get => (_current ?? NoView).All; set => (_current ?? NoView).All = value; }
    private Dictionary<string, long> _indexedAt { get => (_current ?? NoView).IndexedAt; set => (_current ?? NoView).IndexedAt = value; }
    private BlendResult? _shown { get => _current?.Shown; set { if (_current is not null) _current.Shown = value; } }
    private List<Post> _indexed { get => (_current ?? NoView).Indexed; set => (_current ?? NoView).Indexed = value; }
    private Dictionary<string, List<long>> _indexedFrom { get => (_current ?? NoView).IndexedFrom; set => (_current ?? NoView).IndexedFrom = value; }
    private Dictionary<Site, int?> _counts => (_current ?? NoView).Counts;
    private Dictionary<Site, string> _how => (_current ?? NoView).How;
    private readonly HashSet<string> _ticked = new();
    private int _tickAnchor = -1;
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _seenTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private int _randomSeed = Environment.TickCount;

    private void SetUpGrid()
    {
        View.Images = _thumbs;
        View.IsTicked = e => _ticked.Contains(e.Key);
        View.MarksOf = e => _marks.Of(e);
        View.FromLabel = e => _settings.ShowFromTag && _current is { SearchIds.Count: > 1 } && e.FromSearches.Count > 0 ? string.Join(", ", e.FromSearches.Select(NameOfSearch).Where(n => n.Length > 0).Take(2)) : null;
        View.TileSize = _settings.TileSize;
        View.Gap = _settings.Gap;
        View.ShowBadges = _settings.ShowSiteBadges;
        View.OffsetChanged += SyncScrollBar;
        View.OffsetChanged += () => { if (_hoverShown >= 0 && _hoverCard is { IsMouseOver: false }) HideHover(); };
        View.Activated += i => OpenViewer(i);
        View.MiddleClicked += i => OpenViewer(i, newTab: true);
        View.Clicked += OnTileClick;
        View.ContextRequested += OnTileContext;
        View.TileSizeChanged += s => { _settings.TileSize = s; SizeSlider.Value = s; _settings.Save(); };
        View.HoverChanged += OnHover;
        // marking what's gone past as seen happens off the window's thread (jumping to the end of a big view passes thousands)
        View.ScrolledPast += past => { _seenChanged = true; Task.Run(() => _marks.MarkSeen(past)); };
        View.HeaderClicked += k => { var cur = _current?.Sort.FirstOrDefault(); bool desc = cur?.Key == k ? !cur.Descending : true; SetSort(new() { new SortLevel(k, desc) }); };
        View.NearEnd += () => _ = LoadMoreAsync();
        SizeSlider.Value = _settings.TileSize;
        (_settings.Layout switch { "Grid" => LayGrid, "List" => LayList, _ => LayMasonry }).IsChecked = true;
        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); Combine(keepPosition: true); };
        _seenTimer.Tick += (_, _) => FlushSeen();
        _seenTimer.Start();
        ApplySidebar();
    }

    private void FlushSeen(bool wait = false)
    {
        var t = Task.Run(() => { try { _marks.Flush(); } catch (Exception e) { AppLog.Warn("Couldn't save what you've seen: " + e.Message); } });
        if (wait) t.Wait(5000);
        if (_seenChanged) { _seenChanged = false; RefreshSideSoon(); }
    }
    private bool _seenChanged;

    private void StartBrowse()
    {
        StartTabs();
        RefreshSearches();
        OpenAll();
    }

    private void ShowEmptyStart()
    {
        ShowEmpty("\uE721", "Search for an artist, a character or any tags: every site's results come back blended together. Save a search as a tag to keep it, or import the searches you already have.",
            ("Import searches…", () => ShowScreen("Import"), true), ("Focus the search box", () => { SearchBox.Focus(); }, false));
    }

    // ---- the saved tags list ----

    private readonly DispatcherTimer _sideTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private DateTime _lastCounts = DateTime.MinValue;
    private Dictionary<long, int> _countCache = new(), _newCache = new();
    private bool _countsRunning;

    /// <summary>Recounts posts and new posts per saved tag in the background, then redraws the list.</summary>
    private readonly DispatcherTimer _sideBuildTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    /// <summary>Redraws the saved-tag list soon (what's indexing), without reading the counts again.</summary>
    private void BuildSideSoon() { if (!_sideBuildTimer.IsEnabled) { _sideBuildTimer.Tick -= SideBuildTick; _sideBuildTimer.Tick += SideBuildTick; _sideBuildTimer.Start(); } }
    private string _sideBuiltFor = "";
    private void SideBuildTick(object? s, EventArgs e)
    {
        _sideBuildTimer.Stop();
        // only when what the list shows about indexing has changed (which saved tag is indexing), not on every page fetched
        string key = $"{_indexer.Current?.Search}";
        if (key == _sideBuiltFor) return;
        _sideBuiltFor = key;
        BuildSide();
    }

    private void RefreshSideSoon() { if (!_sideTimer.IsEnabled) { _sideTimer.Tick -= SideTick; _sideTimer.Tick += SideTick; _sideTimer.Start(); } }
    private void SideTick(object? s, EventArgs e)
    {
        _sideTimer.Stop();
        if (_countsRunning) { RefreshSideSoon(); return; }
        // counting new posts reads the whole index: at most every 20 seconds while indexing runs
        if (_indexer.Current is not null && DateTime.UtcNow - _lastCounts < TimeSpan.FromSeconds(20)) { _sideTimer.Interval = TimeSpan.FromSeconds(20) - (DateTime.UtcNow - _lastCounts); _sideTimer.Start(); return; }
        _sideTimer.Interval = TimeSpan.FromMilliseconds(800);
        _lastCounts = DateTime.UtcNow;
        _countsRunning = true;
        Task.Run(() => (_db.CountsBySearch(), _db.NewCounts())).ContinueWith(t =>
        {
            _countsRunning = false;
            if (t.Exception is null) { _countCache = t.Result.Item1; _newCache = t.Result.Item2; }
            BuildSide();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void RefreshSearches()
    {
        _searches = _db.Searches();
        _categories = _db.Categories();
        BuildSide();
        RefreshSideSoon();
    }

    private string NameOfSearch(long id) => _searches.FirstOrDefault(s => s.Id == id)?.Name ?? "";

    private string _sideSort = "Name";
    private readonly HashSet<long> _sideMulti = new();

    private void BuildSide()
    {
        var counts = _countCache;
        var fresh = _newCache;
        string q = SideSearch.Text.Trim();
        SideHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SideSortBtn.Content = "Sort: " + _sideSort + " ▾";
        SideTop.Children.Clear();
        int totalNew = fresh.Values.Sum();

        SideTop.Children.Add(SideRow(null, "All saved tags", _searches.Count.ToString("N0"), totalNew, _current?.IsAll == true, (string?)null,
            e => OpenAll(WantsNewTab(e)), null, tip: "Every saved tag in one blended view (middle-click or Ctrl+click: new tab)"));
        var favRow = SideRow(null, "Favourites", "", 0, _current?.Kind == "favourites", (string?)null, e => OpenFavourites(WantsNewTab(e)), null, tip: "Your favourites on your accounts, blended");
        SideTop.Children.Add(favRow);
        foreach (var c in _categories)
        {
            var members = _searches.Where(s => s.Categories.Contains(c.Id)).ToList();
            int n = members.Sum(m => fresh.GetValueOrDefault(m.Id));
            var cat = c;
            SideTop.Children.Add(SideRow(null, c.Name, members.Count.ToString("N0"), n, _current?.CategoryId == c.Id, c.Colour,
                e => OpenCategory(cat, WantsNewTab(e)), anchor => CategoryMenu(anchor, cat), tip: $"Every saved tag in {c.Name}, blended"));
        }

        long sideCat = _settings.SideCollection;
        IEnumerable<SavedSearch> list = _searches.Where(InSideCat).Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Queries.Values.SelectMany(x => x).Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase)));
        list = _sideSort switch
        {
            "New" => list.OrderByDescending(s => fresh.GetValueOrDefault(s.Id)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            "Posts" => list.OrderByDescending(s => counts.GetValueOrDefault(s.Id)),
            "Added" => list.OrderByDescending(s => s.CreatedUtc),
            _ => list.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
        };
        list = list.OrderByDescending(s => s.Pinned);
        var shown = list.ToList();
        SideCount.Text = q.Length == 0 && sideCat == 0 ? Human.Count(_searches.Count, "saved tag", "saved tags") : $"{shown.Count:N0} of {_searches.Count:N0}";
        UpdateSideCatChip();
        var sv = SideList.Scroller; double off = sv?.VerticalOffset ?? 0;
        if (_searches.Count == 0)
            SideList.Set(new[] { 0 }, _ => Ui.Note("No saved tags yet. Search, then press Save as tag; or import the searches you have (the import button above)."));
        else
            SideList.Set(shown, ss =>
            {
                string detail = ss.LiveOnly ? "live" : _indexer.Current?.Search == ss.Id ? "indexing…" : _indexer.IsBusyWith(ss.Id) ? "waiting" : _countCache.GetValueOrDefault(ss.Id).ToString("N0");
                bool on = _current?.SearchIds.Contains(ss.Id) == true && _current.CategoryId is null && !_current.IsAll;
                var inCats = _categories.Where(c => ss.Categories.Contains(c.Id)).ToList();
                return SideRow(ss.Pinned ? "\uE718" : ss.HideFromAll ? "\uED1A" : null, ss.Name, detail, _newCache.GetValueOrDefault(ss.Id), on, inCats.Select(c => c.Colour).ToList(),
                    e =>
                    {
                        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && e?.ChangedButton == MouseButton.Left)
                        {
                            // Shift+click blends several saved tags together
                            if (_sideMulti.Count == 0 && _current?.SearchIds is { Count: > 0 } cur) _sideMulti.UnionWith(cur);
                            if (!_sideMulti.Add(ss.Id)) _sideMulti.Remove(ss.Id);
                            if (_sideMulti.Count > 0) OpenMany(_sideMulti.ToList());
                        }
                        else { _sideMulti.Clear(); OpenSaved(ss, WantsNewTab(e)); }
                    },
                    anchor => SearchMenu(anchor, ss),
                    tip: (inCats.Count > 0 ? "In " + string.Join(", ", inCats.Select(c => c.Name)) : "In no collection") + (ss.HideFromAll ? "\nHidden from All saved tags" : "") + "\n\n" + string.Join("\n", Sites.All.Where(x => ss.Queries.ContainsKey(x)).Select(x => $"{Sites.Name(x)}: {string.Join(" | ", ss.Queries[x])}{(ss.Off.Contains(x) ? " (off)" : "")}")) + "\n\nMiddle-click or Ctrl+click: open in a new tab · Shift+click: blend with the others");
            });
        if (sv is not null && off > 0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => sv.ScrollToVerticalOffset(off));
        SetRailBadge("Browse", 0);
    }

    /// <summary>Which row is lit up follows the view, without rebuilding the list.</summary>
    private void UpdateSideHighlight()
    {
        BuildSideTopOnly();
        if (SideList.ItemsSource is System.Collections.IList l && l.Count > 0) { var sv = SideList.Scroller; double off = sv?.VerticalOffset ?? 0; SideList.ItemsSource = null; SideList.ItemsSource = l; if (sv is not null) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => sv.ScrollToVerticalOffset(off)); }
    }

    private void BuildSideTopOnly()
    {
        int i = 0;
        foreach (var r in SideTop.Children.OfType<Border>())
        {
            bool on = i == 0 ? _current?.IsAll == true : i == 1 ? _current?.Kind == "favourites" : _current?.CategoryId == _categories.ElementAtOrDefault(i - 2)?.Id;
            if (r.Child is DockPanel dp && dp.Children.OfType<TextBlock>().LastOrDefault() is { } name) name.Foreground = on ? Ui.R("Accent") : Ui.R("Text");
            i++;
        }
    }

    /// <summary>One line of the sidebar: the name, then how many (faint) and how many are new (+12 in the accent). The chosen
    /// one is in the accent; hovering lifts the row. Rows reach 8 px past the text on both sides so names line up with the labels.</summary>
    private FrameworkElement SideRow(string? glyph, string name, string detail, int fresh, bool on, string? dot, Action<MouseButtonEventArgs?> click, Action<FrameworkElement>? menu, string? tip = null)
        => SideRow(glyph, name, detail, fresh, on, dot is null ? null : new[] { dot }, click, menu, tip);

    private FrameworkElement SideRow(string? glyph, string name, string detail, int fresh, bool on, IReadOnlyList<string>? dots, Action<MouseButtonEventArgs?> click, Action<FrameworkElement>? menu, string? tip = null)
    {
        var row = new DockPanel { LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (detail.Length > 0) right.Children.Add(new TextBlock { Text = detail, Foreground = Ui.R("Faint"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
        if (fresh > 0) right.Children.Add(new TextBlock { Text = "+" + (fresh > 9999 ? "9,999" : fresh.ToString("N0")), Foreground = Ui.R("Accent"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), ToolTip = $"{fresh:N0} new since you last looked", Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
        DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        if (dots is { Count: > 0 })
        {
            // a dot for each collection it's in (up to three, overlapping a little)
            var dp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            for (int k = 0; k < Math.Min(3, dots.Count); k++)
            {
                var d = new Ellipse { Width = 7, Height = 7, Fill = Ui.Brush(dots[k]), Stroke = Ui.R("Ground"), StrokeThickness = k > 0 ? 1 : 0, Margin = new Thickness(k > 0 ? -2 : 0, 0, 0, 0) };
                dp.Children.Add(d);
            }
            DockPanel.SetDock(dp, Dock.Left); row.Children.Add(dp);
        }
        if (glyph is not null) { var g = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 10, Foreground = Ui.R("Faint"), Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(g, Dock.Left); row.Children.Add(g); }
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ui.R("Accent") : Ui.R("Text") });
        var b = new Border { Child = row, Height = (double)FindResource("Rh") + 2, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(-8, 0, -8, 0), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseUp += (_, e) => { if (e.ChangedButton is MouseButton.Left or MouseButton.Middle) { click(e); e.Handled = true; } };
        if (menu is not null) b.MouseRightButtonUp += (_, e) => { menu(b); e.Handled = true; };
        return b;
    }

    private void OnSideSearch(object s, TextChangedEventArgs e) => BuildSide();

    private void OnSideSort(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var (id, label) in new[] { ("Name", "Name"), ("New", "Most new posts"), ("Posts", "Most posts"), ("Added", "Recently saved") })
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = _sideSort == id };
            string k = id; mi.Click += (_, _) => { _sideSort = k; BuildSide(); };
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = SideSortBtn; menu.IsOpen = true;
    }

    private void SearchMenu(FrameworkElement anchor, SavedSearch s)
    {
        var menu = new ContextMenu();
        void Add(string label, Action a) { var mi = new MenuItem { Header = label }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Add("Open", () => OpenSaved(s));
        Add("Open in a new tab", () => OpenSaved(s, true));
        Add("Edit…", () => EditSearch(s));
        var cats = new MenuItem { Header = "Collections" };
        foreach (var c in _categories)
        {
            var mi = new MenuItem { Header = c.Name, IsCheckable = true, IsChecked = s.Categories.Contains(c.Id), StaysOpenOnClick = true };
            var cc = c;
            mi.Click += (_, _) => { if (mi.IsChecked) s.Categories.Add(cc.Id); else s.Categories.Remove(cc.Id); _db.SaveSearch(s); RefreshSideSoon(); };
            cats.Items.Add(mi);
        }
        var newCat = new MenuItem { Header = "New collection…" };
        newCat.Click += (_, _) => { if (NewCategory() is { } c) { s.Categories.Add(c.Id); _db.SaveSearch(s); RefreshSearches(); } };
        cats.Items.Add(newCat);
        menu.Items.Add(cats);
        Add(s.Pinned ? "Unpin" : "Pin to the top", () => { s.Pinned = !s.Pinned; _db.SaveSearch(s); RefreshSearches(); });
        Add(s.HideFromAll ? "Show in All saved tags" : "Hide from All saved tags", () => SetHiddenFromAll(new[] { s }, !s.HideFromAll));
        Add("Check for new posts", () => { _indexer.Enqueue(s.Id, first: true); Toast($"Checking {s.Name} for new posts."); });
        Add("Refresh everything (scores and tags)", () => { _indexer.Enqueue(s.Id, full: true, first: true); Toast($"Fetching every post of {s.Name} again."); });
        Add("Mark all seen", () => MarkAllSeen(new[] { s.Id }));
        menu.Items.Add(new Separator());
        Add("Delete…", () =>
        {
            if (!Dialog.Ask(this, $"Delete the saved tag \"{s.Name}\"?", "Its searches and Tsugi's index of its posts are forgotten. Nothing on the sites or on your PC changes, and downloaded files stay where they are.", "Delete saved tag", true)) return;
            _db.DeleteSearch(s.Id);
            AppLog.Info($"Saved tag deleted: {s.Name}");
            RefreshSearches();
            if (_current?.SearchIds.Contains(s.Id) == true) OpenAll();
        });
        menu.PlacementTarget = anchor; menu.IsOpen = true;
    }

    private void CategoryMenu(FrameworkElement anchor, Category c)
    {
        var menu = new ContextMenu();
        void Add(string label, Action a) { var mi = new MenuItem { Header = label }; mi.Click += (_, _) => a(); menu.Items.Add(mi); }
        Add("Open", () => OpenCategory(c));
        Add("Open in a new tab", () => OpenCategory(c, true));
        Add("Rename…", () => { if (Ui.Ask(this, "Rename collection", "A new name:", c.Name, "Rename", t => t.Trim().Length == 0 ? "Give it a name." : null) is { } n) { c.Name = n.Trim(); _db.SaveCategory(c); RefreshSearches(); } });
        Add("Colour…", () => Ui.PickColour(anchor, c.Colour, h => { c.Colour = h; _db.SaveCategory(c); RefreshSearches(); }));
        Add("Move up", () => MoveCategory(c, -1));
        Add("Move down", () => MoveCategory(c, 1));
        Add("Mark all seen", () => MarkAllSeen(_searches.Where(s => s.Categories.Contains(c.Id)).Select(s => s.Id).ToList()));
        menu.Items.Add(new Separator());
        Add("Delete…", () =>
        {
            if (!Dialog.Ask(this, $"Delete the collection \"{c.Name}\"?", "Its saved tags stay; they're just no longer in this collection.", "Delete collection", true)) return;
            foreach (var s in _searches.Where(s => s.Categories.Remove(c.Id))) _db.SaveSearch(s);
            _db.DeleteCategory(c.Id);
            RefreshSearches();
        });
        menu.PlacementTarget = anchor; menu.IsOpen = true;
    }

    private void MoveCategory(Category c, int dir)
    {
        var list = _categories.ToList();
        int i = list.IndexOf(c), j = i + dir;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        for (int k = 0; k < list.Count; k++) { list[k].Order = k; _db.SaveCategory(list[k]); }
        RefreshSearches();
    }

    private void OnNewCategory(object s, RoutedEventArgs e) { NewCategory(); RefreshSearches(); }

    private Category? NewCategory()
    {
        string? name = Ui.Ask(this, "New collection", "Collections group saved tags (Artists, Styles, Content…). A tag can be in as many as you like.", "", "Make collection",
            t => t.Trim().Length == 0 ? "Give it a name." : _categories.Any(c => c.Name.Equals(t.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There's already a collection with that name." : null);
        if (name is null) return null;
        var c = new Category { Name = name.Trim(), Colour = Looks.Category[_categories.Count % Looks.Category.Length], Order = _categories.Count };
        _db.SaveCategory(c);
        _categories = _db.Categories();
        return c;
    }

    private void MarkAllSeen(IReadOnlyCollection<long> ids)
    {
        Task.Run(() => { var (posts, _, _) = _db.LoadSearches(ids); _marks.MarkAllSeen(Blend.Merge(posts)); _marks.Flush(); return posts.Count; })
            .ContinueWith(t => { if (t.Exception is null) Toast($"Marked {t.Result:N0} posts as seen."); RefreshSideSoon(); View.InvalidateVisual(); }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---- opening views ----

    /// <summary>Goes to a view in this tab (Back returns to where you were).</summary>
    private void Open(ViewState v, bool newTab = false) => Go(v, newTab);

    /// <summary>Makes a view the one on screen: its header, its strip and its tiles (at once if it's loaded, else it loads).</summary>
    private void ActivateView(ViewState v)
    {
        Dispatcher.BeginInvoke(UpdateNewPostsBtn);
        if (_current is { } old && old != v) { old.Cts.Cancel(); old.Cts = new(); }
        _current = v;
        _ticked.Clear(); UpdateTickBar();
        _loadGen++;
        _readingIndex = false;
        SearchBox.Text = v.Draft is { } d && v.Kind != "favourites" ? DisplayQuery(d) : "";
        SaveTagText.Text = v.IsSingleSaved ? "Update tag" : "Save as tag";
        SaveTagBtn.Visibility = v.Draft is not null && v.Kind != "favourites" ? Visibility.Visible : Visibility.Collapsed;
        ShowHeader(true);
        BuildSiteStrip();
        UpdateSortText(); UpdateChips();
        UpdateSideHighlight();
        Empty.Visibility = Visibility.Collapsed;
        if (v.Loaded) ApplyView(false);
        else
        {
            View.SetItems(new(), false);
            Reload(keepPosition: false, rebuild: true);
        }
    }

    /// <summary>What the search box shows for a search: the words used on most sites.</summary>
    private static string DisplayQuery(SavedSearch d)
    {
        var first = Sites.All.Where(s => d.Queries.ContainsKey(s) && d.Queries[s].Count > 0).Select(s => (s, q: d.Queries[s][0])).FirstOrDefault();
        if (first.q is null) return d.Name;
        return Sites.TitleCaseTags(first.s) ? TagText.ToSnake(first.q) : first.q;
    }

    private ViewState AllView() => new() { Kind = "all", Title = "All saved tags", IsAll = true, SearchIds = _searches.Where(s => !s.HideFromAll).Select(s => s.Id).ToList(), Sort = _settings.DefaultSort.ToList() };
    private void OpenAll(bool newTab = false) => Open(AllView(), newTab);

    private void OpenCategory(Category c, bool newTab = false) { SetSideCat(c.Id); OpenCategoryView(c, newTab); }
    private void OpenCategoryView(Category c, bool newTab = false) => Open(new ViewState { Kind = "category", Title = c.Name, CategoryId = c.Id, SearchIds = _searches.Where(s => s.Categories.Contains(c.Id)).Select(s => s.Id).ToList(), Sort = _settings.DefaultSort.ToList() }, newTab);

    private void OpenMany(List<long> ids) => Open(new ViewState { Kind = "many", Title = $"{ids.Count} saved tags", SearchIds = ids, Sort = _settings.DefaultSort.ToList() });

    private void OpenSaved(SavedSearch s, bool newTab = false)
    {
        var d = s.Clone();
        Open(new ViewState { Kind = "saved", Title = s.Name, Draft = d, SearchIds = new() { s.Id }, Filters = d.Filters.Clone(), Sort = d.Sort.Count > 0 ? d.Sort.ToList() : _settings.DefaultSort.ToList() }, newTab);
        // never indexed, or not checked for an hour: index or check it now, in front of anything else waiting (opening the app only
        // checks saved tags every few hours, so this keeps the one you look at up to date)
        if (!s.LiveOnly)
        {
            var st = _db.States(s.Id);
            if (st.Count == 0 || st.Any(x => !x.Complete || x.LastCheck is null || DateTime.UtcNow - x.LastCheck > TimeSpan.FromHours(1))) _indexer.Enqueue(s.Id, first: true);
        }
        Remember(new HistoryEntry { Kind = HistoryKind.SavedTag, Title = s.Name, Key = s.Id.ToString(), Detail = string.Join(" · ", s.Queries.Where(kv => kv.Value.Count > 0).Select(kv => $"{Sites.Name(kv.Key)}: {string.Join(" | ", kv.Value)}")) });
    }

    /// <summary>Your favourites on every site Tsugi can read them from, blended like any other view.</summary>
    private void OpenFavourites(bool newTab = false)
    {
        var d = new SavedSearch { Name = "Favourites" };
        foreach (var c in _sites.All) if (c.FavouritesQuery is { } q && (c.Site != Site.Gelbooru || _accounts[c.Site].Key.Length > 0)) d.Queries[c.Site] = new() { q };
        var v = new ViewState { Kind = "favourites", Title = "Favourites", Draft = d, Sort = new() { new SortLevel(SortKey.Favourited, true) } };
        Open(v, newTab);
    }

    /// <summary>A new search from the box: each site gets the tags in its own spelling, then the matcher looks for better matches.</summary>
    private void RunSearch(string text, bool newTab = false)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        Remember(new HistoryEntry { Kind = HistoryKind.Search, Title = text, Key = text.ToLowerInvariant() });
        var d = new SavedSearch { Name = text };
        foreach (var s in Sites.All)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var tags = words.Where(w => !w.StartsWith('-') && !TagText.IsMeta(w)).Select(w => TagText.ForSite(w, s)).ToList();
            var extra = words.Where(w => w.StartsWith('-') || TagText.IsMeta(w)).ToList();
            if (tags.Count == 0) continue;
            d.Queries[s] = new() { TagText.JoinQuery(Sites.TitleCaseTags(s) ? tags : tags.Concat(extra), s) };
        }
        foreach (var off in _settings.DefaultOff) d.Off.Add(off);
        // a search that's already a saved tag opens it
        var same = _searches.FirstOrDefault(x => x.CanonicalTags().SetEquals(d.CanonicalTags()));
        if (same is not null) { OpenSaved(same, newTab); Toast($"That's your saved tag \"{same.Name}\"."); return; }
        var view = new ViewState { Kind = "search", Title = text, Draft = d, Sort = _settings.DefaultSort.ToList() };
        Open(view, newTab);
        _ = AutoMatchAsync(view, d, text);
    }

    /// <summary>Finds each site's spelling of the search (aliases, other names, Title Case), then searches again if any changed.</summary>
    private async Task AutoMatchAsync(ViewState v, SavedSearch d, string text)
    {
        if (v.Draft != d) return;
        if (_current == v) { _matching = true; BuildSiteStrip(); }
        try
        {
            var m = await _matcher.MatchAllAsync(text, Site.Danbooru, CancellationToken.None);
            bool changed = false;
            foreach (var (site, match) in m)
            {
                v.Counts[site] = match.Count;
                v.How[site] = match.How;
                if (d.Queries.TryGetValue(site, out var qs) && qs.Count == 1 && qs[0] != match.Query && match.Count is > 0) { qs[0] = match.Query; changed = true; }
            }
            if (changed) { if (_current == v) Reload(keepPosition: false, rebuild: true); else v.Unload(); AppLog.Info("Each site's tags for this search: " + string.Join(" · ", d.Queries.Select(kv => $"{Sites.Name(kv.Key)} {string.Join(" | ", kv.Value)}"))); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { AppLog.Warn("Matching the search on each site didn't finish: " + e.Message); }
        finally { _matching = false; if (_current == v) BuildSiteStrip(); }
    }

    private bool _matching;

    // ---- loading and blending ----

    /// <summary>Gathers the posts (index and/or live), blends, filters, sorts and shows them.</summary>
    private void Reload(bool keepPosition, bool rebuild = false)
    {
        var v = _current;
        if (v is null) return;
        if (v.Fixed is not null) { _allEntries = v.Fixed; v.Loaded = true; ApplyView(keepPosition); return; }
        if (rebuild)
        {
            v.Feed = null;
            var live = new List<(Site, string)>();
            if (v.Draft is { } d && (d.Id == 0 || d.LiveOnly || _db.CountInSearch(d.Id) == 0 || DraftDiffers(d)))
                foreach (var s in d.ActiveSites) foreach (var q in d.SiteQueries(s)) live.Add((s, q));
            else
                foreach (var id in v.SearchIds)
                    if (_searches.FirstOrDefault(x => x.Id == id) is { LiveOnly: true } lo)
                        foreach (var s in lo.ActiveSites) foreach (var q in lo.SiteQueries(s)) live.Add((s, q));
            if (live.Count > 0)
            {
                var feed = new LiveFeed(_sites, live) { KeepOrder = v.Kind == "favourites" };
                v.Feed = feed;
                feed.Changed += () => Dispatcher.BeginInvoke(() => { if (_current == v) { BuildSiteStrip(); if (!_reloadTimer.IsEnabled) _reloadTimer.Start(); } });
                _ = Task.Run(async () => { try { await feed.StartAsync(v.Cts.Token); await feed.FillAsync(150, v.Cts.Token); } catch (OperationCanceledException) { } });
            }
        }

        // indexed posts for saved tags (not when the draft has been edited: it's searched live until saved). Read in the background.
        bool useIndex = v.Draft is null || (v.Draft.Id > 0 && !DraftDiffers(v.Draft) && !v.Draft.LiveOnly);
        var ids = useIndex ? v.SearchIds.Where(id => _searches.FirstOrDefault(x => x.Id == id) is { LiveOnly: false }).ToList() : new List<long>();
        int gen = ++_loadGen;
        v.NewWaiting = false; UpdateNewPostsBtn();
        _readingIndex = ids.Count > 0;
        if (ids.Count > 0 && (rebuild || _allEntries.Count == 0)) { Loading.Visibility = Visibility.Visible; LoadingText.Text = "Reading the index…"; }
        Task.Run(() =>
        {
            // one read of the index at a time: a read that's been overtaken by a newer one is skipped before it starts
            lock (_indexReadLock)
            {
                if (gen != _loadGen) return (new List<Post>(), new Dictionary<string, List<long>>(), new Dictionary<string, long>());
                var (p, f, added) = ids.Count > 0 ? _db.LoadSearches(ids) : (new List<Post>(), new Dictionary<string, List<long>>(), new Dictionary<string, long>());
                return (p, f, added);
            }
        }).ContinueWith(t =>
        {
            if (gen != _loadGen || _current != v) return;
            _readingIndex = false;
            LoadingText.Text = "Loading more…";
            if (t.Exception is { } ex) { AppLog.Error("Reading the index failed: " + ex.InnerException?.Message); return; }
            var (posts, from, added) = t.Result;
            _indexed = posts; _indexedFrom = from; _indexedAt = added;
            Combine(keepPosition);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private int _loadGen;
    private readonly object _indexReadLock = new();
    private bool _readingIndex;

    /// <summary>Indexed posts plus whatever the live searches have loaded, blended (used when live results arrive).</summary>
    private void Combine(bool keepPosition)
    {
        var v = _current;
        if (v is null) return;
        var posts = v.Feed is null ? _indexed : _indexed.Concat(v.Feed.Ready()).ToList();
        var from = _indexedFrom;
        if (posts.Count < BigView) { _allEntries = Blend.Merge(posts, from); v.Loaded = true; ApplyView(keepPosition); return; }
        // many posts: blended off the screen's thread, so the window stays quick
        int gen = ++_combineGen;
        Task.Run(() => Blend.Merge(posts, from)).ContinueWith(t =>
        {
            if (gen != _combineGen || _current != v || t.Exception is not null) return;
            _allEntries = t.Result; v.Loaded = true; ApplyView(keepPosition);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Filters and sorts what's loaded (no fetching): used when a filter or sort changes.</summary>
    private const int BigView = 4000;
    private int _combineGen, _applyGen;

    private void ApplyView(bool keepPosition)
    {
        var v = _current;
        if (v is null) return;
        var all = _allEntries; var filters = v.Filters; var sort = v.Sort.ToList(); int seed = _randomSeed; var at = _indexedAt;
        var names = _searches.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var feed = v.Feed;
        Func<Entry, long?>? favOrder = feed is { KeepOrder: true } ? e => e.Copies.Select(c => feed.OrderOf(c.Key)).Where(o => o is not null).DefaultIfEmpty(null).Min() : null;
        BlendResult Work() => Blend.Apply(all, filters, sort, _marks, DateTime.UtcNow, seed,
            e => at.TryGetValue(e.Best.Key, out long t) ? t : 0, e => e.FromSearches.Count > 0 && names.TryGetValue(e.FromSearches.First(), out var nm) ? nm : "", favOrder);
        int gen = ++_applyGen;
        if (all.Count < BigView) { ShowApplied(v, Work(), keepPosition); return; }
        Task.Run(Work).ContinueWith(t => { if (gen == _applyGen && _current == v && t.Exception is null) ShowApplied(v, t.Result, keepPosition); }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>The view whose tiles the grid is showing (until a newly opened view's tiles are ready, the grid still shows the
    /// last one's, and a place mustn't be restored onto those).</summary>
    private ViewState? _shownFor;

    private void ShowApplied(ViewState v, BlendResult res, bool keepPosition)
    {
        _shown = res;
        _shownFor = v;
        View.ListSortKey = v.Sort.FirstOrDefault()?.Key; View.ListSortDesc = v.Sort.FirstOrDefault()?.Descending ?? true;
        View.SetItems(res.Entries, keepPosition);
        View.AnyTicked = _ticked.Count > 0;
        UpdateCount();
        UpdateNote();
        if (res.Entries.Count == 0) ShowNothingFound(); else Empty.Visibility = Visibility.Collapsed;
        Loading.Visibility = _readingIndex || v.Feed is { AllDone: false } f && f.Status.Any(st => st.Loading) ? Visibility.Visible : Visibility.Collapsed;
        RestorePosition();
    }

    private void ShowNothingFound()
    {
        var v = _current!;
        bool loading = _readingIndex || v.Feed is { AllDone: false } || (v.SearchIds.Any(id => _indexer.IsBusyWith(id)));
        if (loading) { ShowEmpty("\uE895", "Loading from the sites…"); return; }
        if (v.Kind == "favourites" && v.Draft is { } fd && fd.Queries.Count == 0) ShowEmpty("\uEB51", "Sign in to your accounts (Settings → Accounts) to see your favourites here.", ("Open Settings", () => ShowScreen("Settings"), true));
        else if (_allEntries.Count > 0) ShowEmpty("\uE71C", $"{_allEntries.Count:N0} posts, but none match the filters.", ("Clear the filters", () => { v.Filters = new FilterSet { ShowDeleted = v.Filters.ShowDeleted }; UpdateChips(); ApplyView(false); }, true));
        else if (v.IsAll && _searches.Count == 0) ShowEmptyStart();
        else if (v.SearchIds.Count == 0 && v.Draft is null) ShowEmpty("\uE8B7", "This collection has no saved tags yet. Right-click a saved tag and choose Collections to add it, or use Manage (the icon by COLLECTIONS).");
        else ShowEmpty("\uE721", "Nothing found. Check each site's tag in the strip above: a site whose tag finds nothing is shown in amber.");
    }

    private bool DraftDiffers(SavedSearch d)
    {
        var saved = _searches.FirstOrDefault(s => s.Id == d.Id);
        if (saved is null) return true;
        bool Same(Dictionary<Site, List<string>> a, Dictionary<Site, List<string>> b) =>
            a.Count(kv => kv.Value.Count > 0) == b.Count(kv => kv.Value.Count > 0) && a.Where(kv => kv.Value.Count > 0).All(kv => b.TryGetValue(kv.Key, out var o) && o.SequenceEqual(kv.Value));
        return !Same(d.Queries, saved.Queries) || !d.Off.SetEquals(saved.Off) || d.Extra != saved.Extra;
    }

    private bool _loadingMore;
    private async Task LoadMoreAsync()
    {
        var v = _current;
        if (v?.Feed is not { } feed || feed.AllDone || _loadingMore) return;
        _loadingMore = true;
        try { await feed.FillAsync(feed.Ready().Count + 150, v.Cts.Token); }
        catch (OperationCanceledException) { }
        finally { _loadingMore = false; }
    }

    private void UpdateCount()
    {
        var v = _current;
        if (v is null || _shown is null) { CountText.Text = ""; return; }
        string n = $"{_shown.Entries.Count:N0} shown";
        if (_shown.Hidden > 0) n += $" · {_shown.Hidden:N0} filtered out";
        if (v.Feed is { AllDone: false }) n += " · more loading as you scroll";
        CountText.Text = n;
        UpdateMeta();
    }

    private void UpdateNote()
    {
        var v = _current;
        var notes = new List<string>();
        if (v is not null && _shown is not null)
        {
            if (_shown.LeftOutNote(v.Sort.FirstOrDefault()?.Key ?? SortKey.Posted) is { } lo) notes.Add(lo);
            if (v.Feed is { AllDone: false } && v.Sort.FirstOrDefault() is { } first && !(first.Key == SortKey.Posted && first.Descending))
                notes.Add($"This is searched live, so it's sorted within what has loaded so far ({_allEntries.Count:N0}); scroll to load more.");
            if (v.Draft is { Id: > 0 } d && DraftDiffers(d)) notes.Add("You've changed this saved tag's searches: these results are live from the sites. Press Update tag to keep the change and index it.");
            foreach (var s in _searches.Where(x => v.SearchIds.Contains(x.Id) && x.LiveOnly).Take(1))
                notes.Add($"{s.Name} has too many posts to index, so it's searched live: filters apply to what has loaded so far.");
            if (v.Feed?.Status.FirstOrDefault(x => x.RateLimited) is { } rl) notes.Add($"{Sites.Name(rl.Site)} asked Tsugi to slow down; it carries on shortly.");
        }
        NoteText.Text = string.Join("  ", notes);
        NoteBar.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- the site strip ----

    /// <summary>The header of the results: the view's name, then one chip per site with its tags and how many it has. The dot
    /// in a chip turns that site off or on for this search; the rest of the chip opens its tags.</summary>
    private void BuildSiteStrip()
    {
        SiteStrip.Children.Clear();
        var v = _current;
        ViewTitle.Text = v is null ? "Tsugi" : v.Draft is { } dd ? (dd.Id > 0 ? dd.Name : DisplayQuery(dd)) : v.Title;
        UpdateMeta();
        if (v?.Draft is not { } d) { SiteStrip.Visibility = Visibility.Collapsed; return; }
        SiteStrip.Visibility = Visibility.Visible;
        foreach (var site in Sites.All)
        {
            var qs = d.Queries.TryGetValue(site, out var l) ? l : new List<string>();
            bool switchedOff = d.Off.Contains(site);
            bool off = switchedOff || qs.Count == 0;
            var status = v.Feed?.Status.Where(x => x.Site == site).ToList() ?? new();
            int? count = status.Count > 0 && status.All(x => x.Total.HasValue) ? status.Sum(x => x.Total) : _counts.GetValueOrDefault(site);
            if (count is null && d.Id > 0) { var st = _db.States(d.Id).Where(x => x.Site == site).ToList(); if (st.Count > 0 && st.All(x => x.Total.HasValue)) count = st.Sum(x => x.Total); }
            bool zero = !off && count == 0;
            string? err = status.FirstOrDefault(x => x.Error is not null)?.Error;
            bool loading = status.Any(x => x.Loading) || (_matching && !off);
            bool problem = zero || err is not null;

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var s2 = site;
            // the switch turns the site on or off for this search
            var sw = new CheckBox { Style = Ui.S("Switch"), IsChecked = !off, IsEnabled = qs.Count > 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0),
                ToolTip = qs.Count == 0 ? $"Not searched on {Sites.Name(site)}: click the chip to add a tag" : switchedOff ? $"Turn {Sites.Name(site)} back on for this search" : $"Turn {Sites.Name(site)} off for this search" };
            sw.Click += (_, e) => { if (sw.IsChecked == true) d.Off.Remove(s2); else d.Off.Add(s2); Reload(false, rebuild: true); BuildSiteStrip(); UpdateNote(); e.Handled = true; };
            sw.PreviewMouseLeftButtonUp += (_, e) => e.Handled = false;
            row.Children.Add(sw);
            var dot = new Ellipse { Width = 7, Height = 7, Fill = off ? Ui.R("Faint") : Ui.Brush(Sites.Colour(site)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = Sites.Name(site), Foreground = off ? Ui.R("Faint") : Ui.R("Text"), VerticalAlignment = VerticalAlignment.Center });
            string label = qs.Count == 0 ? "not searched" : switchedOff ? "off" : string.Join(" | ", qs);
            row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = problem ? Ui.R("Warn") : Ui.R("Faint") });
            bool signIn = err is not null && (err.Contains("API key", StringComparison.OrdinalIgnoreCase) || err.Contains("user name", StringComparison.OrdinalIgnoreCase) || err.Contains("sign in", StringComparison.OrdinalIgnoreCase));
            string countText = off ? "" : signIn ? "needs sign-in" : err is not null ? "problem" : loading ? "…" : count is int c ? c.ToString("N0") : "";
            if (countText.Length > 0) row.Children.Add(new TextBlock { Text = countText, Foreground = problem ? Ui.R("Warn") : Ui.R("Sec"), Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
            var chip = new Border
            {
                Child = row, Background = Brushes.Transparent, BorderBrush = problem ? Ui.R("Warn") : Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Height = 30, Padding = new Thickness(8, 0, 12, 0), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                ToolTip = (err ?? (zero ? $"{Sites.Name(site)} finds nothing for this. Click to correct the tag for {Sites.Name(site)}." : $"Click to change {Sites.Name(site)}'s tags for this search")) + (_how.TryGetValue(site, out var how) ? $"\nFound by: {how}" : "") + (status.Sum(x => x.Hidden) is int h and > 0 ? $"\n{h:N0} posts are hidden from your account by {Sites.Name(site)}." : ""),
            };
            chip.MouseEnter += (_, _) => chip.Background = Ui.R("Raised");
            chip.MouseLeave += (_, _) => chip.Background = Brushes.Transparent;
            chip.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is DependencyObject o && FindParent<CheckBox>(o) is not null) return; EditSiteTags(chip, d, s2); };
            SiteStrip.Children.Add(chip);
        }
        if (d.Extra.Length > 0) SiteStrip.Children.Add(Ui.Chip("All sites: " + d.Extra, () => { d.Extra = ""; Reload(false, true); BuildSiteStrip(); }));
    }

    /// <summary>"704 posts · 38 new" beside the view's name.</summary>
    private void UpdateMeta()
    {
        var v = _current;
        if (v is null) { ViewMeta.Text = ""; return; }
        var parts = new List<string>();
        if (v.Draft is null) parts.Add(Human.Count(v.SearchIds.Count, "saved tag", "saved tags") + " blended");
        if (_shown is not null) parts.Add(Human.Count(_shown.Entries.Count, "post", "posts") + (v.Feed is { AllDone: false } ? "+" : ""));
        int fresh = v.SearchIds.Sum(id => _newCache.GetValueOrDefault(id));
        if (fresh > 0) parts.Add($"{fresh:N0} new");
        ViewMeta.Text = string.Join("  ·  ", parts);
    }

    /// <summary>The pop-out for one site's tags: each tag used there (searched as alternatives), add one with that site's suggestions.</summary>
    private void EditSiteTags(FrameworkElement anchor, SavedSearch d, Site site)
    {
        var stack = new StackPanel();
        stack.Children.Add(Ui.Title($"{Sites.Name(site)}'s tags"));
        stack.Children.Add(Ui.Note(Sites.TitleCaseTags(site) ? "Zerochan writes tags as names (\"Hatsune Miku\"); join several with commas. Several lines are searched as alternatives and blended in." : "Several lines are searched as alternatives (any of them) and blended in."));
        var list = new StackPanel();
        Popup? pop = null;
        void Rebuild()
        {
            list.Children.Clear();
            var qs = d.Queries.TryGetValue(site, out var l) ? l : (d.Queries[site] = new());
            foreach (var q in qs.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var x = Ui.IconBtn("\uE711", () => { qs.Remove(q); Rebuild(); Changed(); }, "Remove this tag for " + Sites.Name(site));
                DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
                // how many posts it has there (read once, then remembered)
                var cnt = new TextBlock { Text = _tagCounts.TryGetValue((site, q), out var known) ? Count(known) : "…", Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }, ToolTip = $"Posts on {Sites.Name(site)}" };
                DockPanel.SetDock(cnt, Dock.Right); row.Children.Add(cnt);
                if (!_tagCounts.ContainsKey((site, q)))
                    _ = Task.Run(async () => { int? n = null; try { n = await _sites[site].CountAsync(q, CancellationToken.None); } catch { } return n; })
                        .ContinueWith(t => { _tagCounts[(site, q)] = t.Result; cnt.Text = Count(t.Result); }, TaskScheduler.FromCurrentSynchronizationContext());
                row.Children.Add(new TextBlock { Text = q, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Children.Add(row);
            }
            if (qs.Count == 0) list.Children.Add(Ui.Note("Not searched on " + Sites.Name(site) + "."));
        }
        void Changed() { Reload(false, rebuild: true); BuildSiteStrip(); UpdateNote(); }
        Rebuild();
        stack.Children.Add(list);
        var box = new TextBox { ToolTip = "Type a tag; suggestions come from " + Sites.Name(site) };
        var sugg = new StackPanel();
        var addAlong = new CheckBox { Content = "Add alongside the tags above (instead of replacing them)", Margin = new Thickness(0, 8, 0, 0), IsChecked = false };
        void Use(string tag)
        {
            var qs = d.Queries.TryGetValue(site, out var l) ? l : (d.Queries[site] = new());
            if (addAlong.IsChecked != true) qs.Clear();
            if (!qs.Contains(tag)) qs.Add(tag);
            d.Off.Remove(site);
            box.Text = ""; sugg.Children.Clear();
            Rebuild(); Changed();
        }
        CancellationTokenSource? typing = null;
        box.TextChanged += async (_, _) =>
        {
            typing?.Cancel(); typing = new CancellationTokenSource(); var ct = typing.Token;
            string t = box.Text.Trim();
            if (t.Length < 2) { sugg.Children.Clear(); return; }
            try
            {
                await Task.Delay(300, ct);
                var hits = await _sites[site].SuggestAsync(t, ct);
                if (ct.IsCancellationRequested) return;
                sugg.Children.Clear();
                foreach (var h in hits.Take(10))
                {
                    var b = new Button { Style = Ui.S("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 2, 6, 2) };
                    var row = new DockPanel();
                    var cnt = new TextBlock { Text = h.Count.ToString("N0"), Foreground = Ui.R("Faint"), Margin = new Thickness(10, 0, 0, 0) };
                    DockPanel.SetDock(cnt, Dock.Right); row.Children.Add(cnt);
                    row.Children.Add(new TextBlock { Text = h.Name, Foreground = KindBrush(h.Kind) });
                    b.Content = row;
                    string name = h.Name;
                    b.Click += (_, _) => Use(name);
                    sugg.Children.Add(b);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { sugg.Children.Clear(); sugg.Children.Add(Ui.Note("Suggestions didn't load: " + ex.Message)); }
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter && box.Text.Trim().Length > 0) { Use(box.Text.Trim()); e.Handled = true; } };
        var boxWrap = Ui.WithHint(box, "Add a tag for " + Sites.Name(site));
        boxWrap.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(boxWrap);
        stack.Children.Add(sugg);
        stack.Children.Add(addAlong);
        var auto = Ui.Btn("Find this site's tag automatically", async () =>
        {
            string from = SearchBox.Text.Trim().Length > 0 ? SearchBox.Text.Trim() : d.Name;
            try
            {
                var m = await _matcher.MatchAllAsync(from, Site.Danbooru, CancellationToken.None);
                if (m.TryGetValue(site, out var mm)) { _counts[site] = mm.Count; _how[site] = mm.How; var qs = d.Queries.TryGetValue(site, out var l) ? l : (d.Queries[site] = new()); qs.Clear(); qs.Add(mm.Query); Rebuild(); Changed(); Toast($"{Sites.Name(site)}: {mm.Query} ({mm.Count?.ToString("N0") ?? "?"} posts, {mm.How})."); }
            }
            catch (Exception ex) { Toast("Couldn't match: " + ex.Message, true); }
        });
        auto.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(auto);
        pop = Ui.Pop(anchor, stack, 380);
        pop.IsOpen = true;
        box.Focus();
    }

    private readonly Dictionary<(Site, string), int?> _tagCounts = new();
    private static string Count(int? n) => n is int v ? v.ToString("N0") : "?";

    public static Brush KindBrush(TagKind k) => k switch
    {
        TagKind.Artist => Ui.Brush("#f2a65a"), TagKind.Copyright => Ui.Brush("#c38bf0"), TagKind.Character => Ui.Brush("#52d39a"), TagKind.Meta => Ui.Brush("#f2e05a"), _ => Ui.R("Text"),
    };

    // ---- search box ----

    private void OnSearchClick(object s, RoutedEventArgs e) { CloseSuggestions(); if (_screen != "Browse") ShowScreen("Browse"); RunSearch(SearchBox.Text, Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); }

    /// <summary>In the search box: ↓ ↑ move through the suggestions (the box keeps the keys), Enter or Tab uses the chosen one,
    /// Enter with none chosen searches (Ctrl+Enter: in a new tab), Esc closes the suggestions, then leaves the box.</summary>
    private void OnSearchKey(object s, KeyEventArgs e)
    {
        bool open = _suggestPop?.IsOpen == true && _suggestRows.Count > 0;
        if (e.Key == Key.Down && open) { _suggestSel = Math.Min(_suggestRows.Count - 1, _suggestSel + 1); MarkSuggestion(); e.Handled = true; }
        else if (e.Key == Key.Up && open) { _suggestSel = Math.Max(-1, _suggestSel - 1); MarkSuggestion(); e.Handled = true; }
        else if ((e.Key == Key.Enter || e.Key == Key.Tab) && open && _suggestSel >= 0) { UseSuggestion(_suggestRows[_suggestSel].name); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            CloseSuggestions();
            if (_screen != "Browse") ShowScreen("Browse");
            RunSearch(SearchBox.Text, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            View.Focus(); e.Handled = true;
        }
        else if (e.Key == Key.Escape) { if (open) CloseSuggestions(); else View.Focus(); e.Handled = true; }
    }

    private CancellationTokenSource? _suggestCts;
    private Popup? _suggestPop;
    private StackPanel? _suggestList;
    private readonly List<(Border row, string name)> _suggestRows = new();
    private int _suggestSel = -1;

    private void CloseSuggestions() { _suggestCts?.Cancel(); if (_suggestPop is not null) _suggestPop.IsOpen = false; }

    private void MarkSuggestion()
    {
        for (int k = 0; k < _suggestRows.Count; k++) _suggestRows[k].row.Background = k == _suggestSel ? Ui.R("Raised2") : Brushes.Transparent;
    }

    private void UseSuggestion(string name)
    {
        var words = SearchBox.Text.Split(' ').ToList();
        words[^1] = name;
        _ignoreTyping = true;
        SearchBox.Text = string.Join(" ", words) + " ";
        _ignoreTyping = false;
        SearchBox.CaretIndex = SearchBox.Text.Length;
        CloseSuggestions();
        SearchBox.Focus();
    }
    private bool _ignoreTyping;

    /// <summary>Danbooru's suggestions for the last word typed (with post counts), so tags are spelt right.</summary>
    private async void OnSearchTyped(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _suggestCts?.Cancel();
        if (_ignoreTyping || !SearchBox.IsKeyboardFocusWithin) return;
        string text = SearchBox.Text;
        string last = text.Split(' ').LastOrDefault() ?? "";
        if (last.Length < 2 || last.StartsWith('-') || TagText.IsMeta(last)) { if (_suggestPop is not null) _suggestPop.IsOpen = false; return; }
        _suggestCts = new CancellationTokenSource(); var ct = _suggestCts.Token;
        try
        {
            await Task.Delay(200, ct);
            var hits = await _sites[Site.Danbooru].SuggestAsync(last, ct);
            if (ct.IsCancellationRequested) return;
            if (hits.Count == 0) { CloseSuggestions(); return; }
            _suggestList ??= new StackPanel();
            _suggestList.Children.Clear(); _suggestRows.Clear(); _suggestSel = -1;
            foreach (var h in hits.Take(10))
            {
                var row = new DockPanel();
                var cnt = new TextBlock { Text = h.Count.ToString("N0"), Foreground = Ui.R("Faint"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(cnt, Dock.Right); row.Children.Add(cnt);
                row.Children.Add(new TextBlock { Text = h.Name, Foreground = KindBrush(h.Kind), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var b = new Border { Child = row, Height = 30, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                string name = h.Name;
                int index = _suggestRows.Count;
                b.MouseEnter += (_, _) => { _suggestSel = index; MarkSuggestion(); };
                b.MouseLeftButtonUp += (_, _) => UseSuggestion(name);
                _suggestRows.Add((b, name));
                _suggestList.Children.Add(b);
            }
            if (_suggestPop is null)
            {
                _suggestPop = Ui.Pop(SearchBox, _suggestList, 460);
                _suggestPop.StaysOpen = false;
                _suggestPop.Focusable = false;
                if (_suggestPop.Child is Border card) card.Padding = new Thickness(4);
            }
            _suggestPop.IsOpen = true;
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    // ---- saving a search as a tag ----

    private void OnSaveTag(object s, RoutedEventArgs e)
    {
        var v = _current;
        if (v?.Draft is not { } d) return;
        if (d.Id > 0)
        {
            d.Filters = v.Filters.Clone(); d.Sort = v.Sort.ToList();
            bool requery = DraftDiffers(d);
            _db.SaveSearch(d);
            RefreshSearches();
            if (requery) { _indexer.Enqueue(d.Id, full: true, first: true); Toast($"Updated \"{d.Name}\": indexing its new searches."); }
            else Toast($"Updated \"{d.Name}\": its filters and sort are kept.");
            OpenSaved(_searches.First(x => x.Id == d.Id));
            return;
        }
        if (AskNewSavedTag("The name for this saved tag, and its collections. It keeps each site's tags, the sites you turned off, and the filters and sort you have now.", d.Name) is not { } ask) return;
        d.Name = ask.name;
        d.Categories.UnionWith(ask.cats);
        d.Filters = v.Filters.Clone(); d.Sort = v.Sort.ToList();
        d.CreatedUtc = DateTime.UtcNow;
        // the categories it goes in
        _db.SaveSearch(d);
        AppLog.Info($"Saved tag made: {d.Name} ({string.Join(" · ", d.Queries.Select(kv => $"{Sites.Name(kv.Key)} {string.Join(" | ", kv.Value)}"))})");
        RefreshSearches();
        _indexer.Enqueue(d.Id, first: true);
        OpenSaved(_searches.First(x => x.Id == d.Id));
        Toast($"Saved \"{d.Name}\". Indexing its posts in the background.");
    }

    /// <summary>The saved tag's editor: name, each site's tags, sites off, extra words and categories.</summary>
    private void EditSearch(SavedSearch s, bool categoriesOnly = false)
    {
        var copy = s.Clone();
        var panel = new StackPanel { Width = 520 };
        var name = new TextBox { Text = copy.Name };
        if (!categoriesOnly)
        {
            panel.Children.Add(Ui.Head("Name")); panel.Children.Add(name);
            panel.Children.Add(Ui.Head("Each site's tags (one search per line; several lines are blended as alternatives)"));
            var boxes = new Dictionary<Site, (TextBox box, CheckBox on)>();
            foreach (var site in Sites.All)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var on = new CheckBox { Content = Sites.Name(site), Width = 110, IsChecked = !copy.Off.Contains(site), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
                DockPanel.SetDock(on, Dock.Left); row.Children.Add(on);
                var box = new TextBox { Text = string.Join("\n", copy.Queries.GetValueOrDefault(site) ?? new()), AcceptsReturn = true, Height = double.NaN, MinHeight = 28, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(6, 4, 6, 4) };
                row.Children.Add(box);
                panel.Children.Add(row);
                boxes[site] = (box, on);
            }
            panel.Children.Add(Ui.Head("Extra words for every site (for example -comic)"));
            var extra = new TextBox { Text = copy.Extra };
            panel.Children.Add(extra);
            panel.Tag = (boxes, extra);
        }
        panel.Children.Add(Ui.Head("Categories"));
        var catWrap = new WrapPanel();
        var catBoxes = new Dictionary<long, CheckBox>();
        foreach (var c in _categories) { var cb = new CheckBox { Content = c.Name, IsChecked = copy.Categories.Contains(c.Id), Margin = new Thickness(0, 3, 14, 3) }; catBoxes[c.Id] = cb; catWrap.Children.Add(cb); }
        if (_categories.Count == 0) catWrap.Children.Add(Ui.Note("No categories yet: make one with + at the top of the saved tags."));
        panel.Children.Add(catWrap);
        if (!Dialog.Custom(this, categoriesOnly ? $"Categories for \"{s.Name}\"" : $"Edit \"{s.Name}\"", panel, "Save")) return;
        foreach (var (id, cb) in catBoxes) { if (cb.IsChecked == true) copy.Categories.Add(id); else copy.Categories.Remove(id); }
        bool requery = false;
        if (!categoriesOnly && panel.Tag is ValueTuple<Dictionary<Site, (TextBox box, CheckBox on)>, TextBox> t)
        {
            var (boxes, extra) = t;
            copy.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : copy.Name;
            foreach (var (site, (box, on)) in boxes)
            {
                var lines = box.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (lines.Count > 0) copy.Queries[site] = lines; else copy.Queries.Remove(site);
                if (on.IsChecked == true) copy.Off.Remove(site); else copy.Off.Add(site);
            }
            copy.Extra = extra.Text.Trim();
            requery = DraftDiffers(copy);
        }
        _db.SaveSearch(copy);
        RefreshSearches();
        if (requery) { _indexer.Enqueue(copy.Id, full: true, first: true); Toast($"Saved. Indexing {copy.Name}'s new searches."); }
        if (_current?.SearchIds.Contains(copy.Id) == true && _current.SearchIds.Count == 1) OpenSaved(_searches.First(x => x.Id == copy.Id));
    }

    // ---- filters, sorts and presets ----

    private void UpdateChips()
    {
        Chips.Children.Clear();
        var v = _current;
        if (v is null) return;
        var d = v.Filters.Describe();
        foreach (var (label, clear) in d)
        {
            var c = clear;
            Chips.Children.Add(Ui.Chip(label, () => { c(v.Filters); UpdateChips(); ApplyView(false); }));
        }
        if (d.Count > 1) Chips.Children.Add(Ui.Btn("Clear all", () => { v.Filters = new FilterSet(); UpdateChips(); ApplyView(false); }, "Ghost"));
        FiltersText.Text = d.Count == 0 ? "none" : $"{d.Count} on";
    }

    private void SetSort(List<SortLevel> sort)
    {
        if (_current is null) return;
        _current.Sort = sort;
        if (sort.Any(s => s.Key == SortKey.Random)) _randomSeed = Environment.TickCount;
        UpdateSortText();
        ApplyView(false);
    }

    private void UpdateSortText() => SortText.Text = _current is { Sort.Count: > 0 } v ? string.Join(", then ", v.Sort.Select(SearchText.SortName)) : "Newest";

    private void OnSortButton(object s, RoutedEventArgs e) => SortPopup(SortBtn);
    private void OnResetView(object s, RoutedEventArgs e) => ResetView();

    /// <summary>Opens the view again as it first opens: the saved tag's own sites, sort and filters (or the defaults), dropping
    /// changes made since. A step in the tab, so Back brings the changed one back.</summary>
    private void ResetView()
    {
        var v = _current;
        if (v is null) return;
        switch (v.Kind)
        {
            case "saved" when v.Draft is { Id: > 0 } d && _searches.FirstOrDefault(x => x.Id == d.Id) is { } saved: OpenSaved(saved); break;
            case "category" when v.CategoryId is long c && _categories.FirstOrDefault(x => x.Id == c) is { } cat: OpenCategory(cat); break;
            case "all": OpenAll(); break;
            case "favourites": OpenFavourites(); break;
            case "search": RunSearch(v.Title); break;
            case "many": OpenMany(v.SearchIds.ToList()); break;
            case "set" when v.Fixed is { } f: v.Filters = new FilterSet(); v.Sort = new(); UpdateChips(); ApplyView(true); break;
            default: v.Filters = new FilterSet(); v.Sort = _settings.DefaultSort.ToList(); UpdateChips(); ApplyView(true); break;
        }
        Toast("Back to how it opens. Back (mouse back) undoes it.");
    }
    private void OnFiltersButton(object s, RoutedEventArgs e) => FiltersPopup(FiltersBtn);

    private void OnPresets(object s, RoutedEventArgs e)
    {
        var v = _current;
        if (v is null) return;
        var menu = new ContextMenu();
        foreach (var p in _settings.Presets)
        {
            var pp = p;
            var mi = new MenuItem { Header = p.Name };
            var use = new MenuItem { Header = "Use" }; use.Click += (_, _) => { v.Filters = pp.Filters.Clone(); if (pp.Sort.Count > 0) v.Sort = pp.Sort.ToList(); UpdateChips(); UpdateSortText(); ApplyView(false); };
            var del = new MenuItem { Header = "Delete preset" }; del.Click += (_, _) => { _settings.Presets.Remove(pp); _settings.Save(); };
            mi.Items.Add(use); mi.Items.Add(del);
            menu.Items.Add(mi);
        }
        if (_settings.Presets.Count > 0) menu.Items.Add(new Separator());
        var save = new MenuItem { Header = "Save these filters and sort as a preset…" };
        save.Click += (_, _) =>
        {
            if (Ui.Ask(this, "Save preset", "A name for these filters and sort:", "", "Save preset", t => t.Trim().Length == 0 ? "Give it a name." : null) is not { } n) return;
            _settings.Presets.RemoveAll(p => p.Name.Equals(n.Trim(), StringComparison.OrdinalIgnoreCase));
            _settings.Presets.Add(new FilterPreset { Name = n.Trim(), Filters = v.Filters.Clone(), Sort = v.Sort.ToList() });
            _settings.Save();
        };
        menu.Items.Add(save);
        var def = new MenuItem { Header = "Use this sort for every view that has none of its own" };
        def.Click += (_, _) => { _settings.DefaultSort = v.Sort.ToList(); _settings.Save(); Toast("Default sort: " + SortText.Text); };
        menu.Items.Add(def);
        menu.PlacementTarget = PresetBtn; menu.IsOpen = true;
    }

    private void OnSizeSlider(object s, RoutedPropertyChangedEventArgs<double> e) { if (View is null) return; View.TileSize = e.NewValue; _settings.TileSize = View.TileSize; _settings.Save(); }

    private void OnLayout(object s, RoutedEventArgs e)
    {
        string m = LayGrid.IsChecked == true ? "Grid" : LayList.IsChecked == true ? "List" : "Masonry";
        if (View is null) return;
        View.Mode = m; _settings.Layout = m; _settings.Save();
    }

    // ---- empty states ----

    private void ShowEmpty(string glyph, string text, params (string label, Action click, bool primary)[] buttons)
    {
        EmptyIcon.Text = glyph; EmptyText.Text = text;
        EmptyButtons.Children.Clear();
        foreach (var (label, click, primary) in buttons) { var b = Ui.Btn(label, click, primary ? "Primary" : null); b.Margin = new Thickness(4, 0, 4, 0); EmptyButtons.Children.Add(b); }
        Empty.Visibility = Visibility.Visible;
    }

    // ---- the header hides while you scroll down and comes back when you scroll up ----

    private bool _headShown = true;
    private double _lastOffset, _travel;

    private void ShowHeader(bool show)
    {
        if (!show && !_settings.HideHeaderOnScroll) show = true;
        if (_headShown == show) return;
        _headShown = show;
        double full = ResultsHead.ActualHeight > 0 ? ResultsHead.ActualHeight : 140;
        if (show)
        {
            ResultsHead.Measure(new Size(ResultsHead.ActualWidth > 0 ? ResultsHead.ActualWidth : 800, double.PositiveInfinity));
            full = ResultsHead.DesiredSize.Height + ResultsHead.Margin.Top;
        }
        // shown or hidden in one step: sliding it changed the window's layout every frame, which with a big view could stall it
        ResultsHead.BeginAnimation(MaxHeightProperty, null);
        ResultsHead.MaxHeight = show ? double.PositiveInfinity : 0;
    }

    private void SyncScrollBar()
    {
        double off = View.Offset, d = off - _lastOffset;
        _lastOffset = off;
        // only your scrolling hides or shows the header (not the tiles being laid out again, which the header itself can cause)
        if (View.ByLayout) { }
        else if (off < 30) { _travel = 0; ShowHeader(true); }
        else if (Math.Abs(d) > 0.5)
        {
            _travel = Math.Sign(d) == Math.Sign(_travel) ? _travel + d : d;
            if (_travel > 80) ShowHeader(false); else if (_travel < -80) ShowHeader(true);
        }
        _syncingBar = true;
        Scroll.Maximum = View.MaxOffset; Scroll.ViewportSize = View.ActualHeight; Scroll.LargeChange = View.ActualHeight * 0.9; Scroll.SmallChange = 80; Scroll.Value = View.Offset;
        Scroll.Visibility = View.MaxOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        _syncingBar = false;
        HideHover();
    }
    private bool _syncingBar;
    private void OnScrollBar(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_syncingBar) View.Offset = e.NewValue; }
}
