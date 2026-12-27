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
}

public partial class MainWindow
{
    private ViewState? _current;
    private List<SavedSearch> _searches = new();
    private List<Category> _categories = new();
    private List<Entry> _allEntries = new();
    private Dictionary<string, long> _indexedAt = new();
    private BlendResult? _shown;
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
        View.Activated += i => OpenViewer(i);
        View.Clicked += OnTileClick;
        View.ContextRequested += OnTileContext;
        View.TileSizeChanged += s => { _settings.TileSize = s; SizeSlider.Value = s; _settings.Save(); };
        View.HoverChanged += OnHover;
        View.ScrolledPast += past => { _marks.MarkSeen(past); _seenChanged = true; };
        View.HeaderClicked += k => { var cur = _current?.Sort.FirstOrDefault(); bool desc = cur?.Key == k ? !cur.Descending : true; SetSort(new() { new SortLevel(k, desc) }); };
        View.NearEnd += () => _ = LoadMoreAsync();
        SizeSlider.Value = _settings.TileSize;
        (_settings.Layout switch { "Grid" => LayGrid, "List" => LayList, _ => LayMasonry }).IsChecked = true;
        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); Combine(keepPosition: true); };
        _seenTimer.Tick += (_, _) => { FlushSeen(); };
        _seenTimer.Start();
        ApplySidebar();
    }

    private void FlushSeen()
    {
        try { _marks.Flush(); } catch (Exception e) { AppLog.Warn("Couldn't save what you've seen: " + e.Message); }
        if (_seenChanged) { _seenChanged = false; RefreshSideSoon(); }
    }
    private bool _seenChanged;

    private void StartBrowse()
    {
        RefreshSearches();
        if (_searches.Count > 0) OpenAll();
        else ShowEmptyStart();
    }

    private void ShowEmptyStart()
    {
        _current = new ViewState { Title = "Search" };
        View.SetItems(new(), false);
        BuildSiteStrip();
        ShowEmpty("\uE721", "Search for an artist, a character or any tags: every site's results come back blended together. Save a search as a tag to keep it, or import the searches you already have.",
            ("Import searches…", () => ShowScreen("Import"), true), ("Focus the search box", () => { SearchBox.Focus(); }, false));
    }

    // ---- the saved tags list ----

    private readonly DispatcherTimer _sideTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private Dictionary<long, int> _countCache = new(), _newCache = new();
    private bool _countsRunning;

    /// <summary>Recounts posts and new posts per saved tag in the background, then redraws the list.</summary>
    private void RefreshSideSoon() { if (!_sideTimer.IsEnabled) { _sideTimer.Tick -= SideTick; _sideTimer.Tick += SideTick; _sideTimer.Start(); } }
    private void SideTick(object? s, EventArgs e)
    {
        _sideTimer.Stop();
        if (_countsRunning) { RefreshSideSoon(); return; }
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
        SideList.Children.Clear(); SideTop.Children.Clear();
        int totalNew = fresh.Values.Sum();

        SideTop.Children.Add(SideRow(null, "All saved tags", _searches.Count.ToString("N0"), totalNew, _current?.IsAll == true, null,
            () => OpenAll(), null, tip: "Every saved tag in one blended view"));

        if (_categories.Count > 0)
        {
            foreach (var c in _categories)
            {
                var members = _searches.Where(s => s.Categories.Contains(c.Id)).ToList();
                int n = members.Sum(m => fresh.GetValueOrDefault(m.Id));
                var cat = c;
                SideTop.Children.Add(SideRow(null, c.Name, members.Count.ToString("N0"), n, _current?.CategoryId == c.Id, c.Colour,
                    () => OpenCategory(cat), anchor => CategoryMenu(anchor, cat), tip: $"Every saved tag in {c.Name}, blended"));
            }
        }

        IEnumerable<SavedSearch> list = _searches.Where(s => q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || s.Queries.Values.SelectMany(x => x).Any(x => x.Contains(q, StringComparison.OrdinalIgnoreCase)));
        list = _sideSort switch
        {
            "New" => list.OrderByDescending(s => fresh.GetValueOrDefault(s.Id)).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
            "Posts" => list.OrderByDescending(s => counts.GetValueOrDefault(s.Id)),
            "Added" => list.OrderByDescending(s => s.CreatedUtc),
            _ => list.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
        };
        list = list.OrderByDescending(s => s.Pinned);
        var shown = list.ToList();
        SideCount.Text = q.Length == 0 ? Human.Count(_searches.Count, "saved tag", "saved tags") : $"{shown.Count:N0} of {_searches.Count:N0}";
        foreach (var s in shown)
        {
            var ss = s;
            string detail = s.LiveOnly ? "live" : _indexer.Current?.Search == s.Id ? "indexing…" : _indexer.IsBusyWith(s.Id) ? "waiting" : counts.GetValueOrDefault(s.Id).ToString("N0");
            bool on = _current?.SearchIds.Contains(s.Id) == true && _current.CategoryId is null && !_current.IsAll;
            SideList.Children.Add(SideRow(s.Pinned ? "\uE718" : null, s.Name, detail, fresh.GetValueOrDefault(s.Id), on, null,
                () =>
                {
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { if (!_sideMulti.Add(ss.Id)) _sideMulti.Remove(ss.Id); if (_current?.SearchIds is { Count: > 0 } cur && !_sideMulti.Any()) _sideMulti.UnionWith(cur); _sideMulti.Add(ss.Id); OpenMany(_sideMulti.ToList()); }
                    else { _sideMulti.Clear(); _sideMulti.Add(ss.Id); OpenSaved(ss); }
                },
                anchor => SearchMenu(anchor, ss),
                tip: string.Join("\n", Sites.All.Where(x => ss.Queries.ContainsKey(x)).Select(x => $"{Sites.Name(x)}: {string.Join(" | ", ss.Queries[x])}{(ss.Off.Contains(x) ? " (off)" : "")}"))));
        }
        if (_searches.Count == 0)
            SideList.Children.Add(Ui.Note("No saved tags yet. Search, then press Save as tag; or import the searches you have (the import button above)."));
        SetRailBadge("Browse", 0);
    }

    /// <summary>One line of the sidebar: the name, then how many (faint) and how many are new (+12 in the accent). The chosen
    /// one is in the accent; hovering lifts the row. Rows reach 8 px past the text on both sides so names line up with the labels.</summary>
    private FrameworkElement SideRow(string? glyph, string name, string detail, int fresh, bool on, string? dot, Action click, Action<FrameworkElement>? menu, string? tip = null)
    {
        var row = new DockPanel { LastChildFill = true };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (fresh > 0) right.Children.Add(new TextBlock { Text = "+" + (fresh > 9999 ? "9,999" : fresh.ToString("N0")), Foreground = Ui.R("Accent"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), ToolTip = $"{fresh:N0} new since you last looked", Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
        right.Children.Insert(0, new TextBlock { Text = detail, Foreground = Ui.R("Faint"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
        DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);
        if (dot is not null) { var d = new Ellipse(); d.Width = d.Height = 7; d.Fill = Ui.Brush(dot); d.Margin = new Thickness(0, 1, 9, 0); d.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(d, Dock.Left); row.Children.Add(d); }
        if (glyph is not null) { var g = new TextBlock { Text = glyph, FontFamily = Ui.Icons, FontSize = 10, Foreground = Ui.R("Faint"), Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(g, Dock.Left); row.Children.Add(g); }
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ui.R("Accent") : Ui.R("Text") });
        var b = new Border { Child = row, Height = (double)FindResource("Rh") + 2, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(-8, 0, -8, 0), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => click();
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
        Add("Edit…", () => EditSearch(s));
        var cats = new MenuItem { Header = "Categories" };
        foreach (var c in _categories)
        {
            var mi = new MenuItem { Header = c.Name, IsCheckable = true, IsChecked = s.Categories.Contains(c.Id), StaysOpenOnClick = true };
            var cc = c;
            mi.Click += (_, _) => { if (mi.IsChecked) s.Categories.Add(cc.Id); else s.Categories.Remove(cc.Id); _db.SaveSearch(s); RefreshSideSoon(); };
            cats.Items.Add(mi);
        }
        var newCat = new MenuItem { Header = "New category…" };
        newCat.Click += (_, _) => { if (NewCategory() is { } c) { s.Categories.Add(c.Id); _db.SaveSearch(s); RefreshSearches(); } };
        cats.Items.Add(newCat);
        menu.Items.Add(cats);
        Add(s.Pinned ? "Unpin" : "Pin to the top", () => { s.Pinned = !s.Pinned; _db.SaveSearch(s); RefreshSearches(); });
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
        Add("Rename…", () => { if (Ui.Ask(this, "Rename category", "A new name:", c.Name, "Rename", t => t.Trim().Length == 0 ? "Give it a name." : null) is { } n) { c.Name = n.Trim(); _db.SaveCategory(c); RefreshSearches(); } });
        Add("Colour…", () => Ui.PickColour(anchor, c.Colour, h => { c.Colour = h; _db.SaveCategory(c); RefreshSearches(); }));
        Add("Move up", () => MoveCategory(c, -1));
        Add("Move down", () => MoveCategory(c, 1));
        Add("Mark all seen", () => MarkAllSeen(_searches.Where(s => s.Categories.Contains(c.Id)).Select(s => s.Id).ToList()));
        menu.Items.Add(new Separator());
        Add("Delete…", () =>
        {
            if (!Dialog.Ask(this, $"Delete the category \"{c.Name}\"?", "Its saved tags stay; they're just no longer in this category.", "Delete category", true)) return;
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
        string? name = Ui.Ask(this, "New category", "Categories group saved tags (Artists, Styles, Content…). A tag can be in as many as you like.", "", "Make category",
            t => t.Trim().Length == 0 ? "Give it a name." : _categories.Any(c => c.Name.Equals(t.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There's already a category with that name." : null);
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

    private void Open(ViewState v)
    {
        _current?.Cts.Cancel();
        _current = v;
        _ticked.Clear(); UpdateTickBar();
        SearchBox.Text = v.Draft is { } d ? DisplayQuery(d) : "";
        SaveTagText.Text = v.IsSingleSaved ? "Update tag" : "Save as tag";
        SaveTagBtn.IsEnabled = v.Draft is not null;
        BuildSiteStrip();
        UpdateSortText(); UpdateChips();
        BuildSide();
        _allEntries = new(); _indexed = new(); _indexedFrom = new();
        View.SetItems(new(), false);
        Reload(keepPosition: false, rebuild: true);
    }

    /// <summary>What the search box shows for a search: the words used on most sites.</summary>
    private static string DisplayQuery(SavedSearch d)
    {
        var first = Sites.All.Where(s => d.Queries.ContainsKey(s) && d.Queries[s].Count > 0).Select(s => (s, q: d.Queries[s][0])).FirstOrDefault();
        if (first.q is null) return d.Name;
        return Sites.TitleCaseTags(first.s) ? TagText.ToSnake(first.q) : first.q;
    }

    private void OpenAll() => Open(new ViewState { Title = "All saved tags", IsAll = true, SearchIds = _searches.Select(s => s.Id).ToList(), Sort = _settings.DefaultSort.ToList() });

    private void OpenCategory(Category c) => Open(new ViewState { Title = c.Name, CategoryId = c.Id, SearchIds = _searches.Where(s => s.Categories.Contains(c.Id)).Select(s => s.Id).ToList(), Sort = _settings.DefaultSort.ToList() });

    private void OpenMany(List<long> ids) => Open(new ViewState { Title = $"{ids.Count} saved tags", SearchIds = ids, Sort = _settings.DefaultSort.ToList() });

    private void OpenSaved(SavedSearch s)
    {
        var d = s.Clone();
        Open(new ViewState { Title = s.Name, Draft = d, SearchIds = new() { s.Id }, Filters = d.Filters.Clone(), Sort = d.Sort.Count > 0 ? d.Sort.ToList() : _settings.DefaultSort.ToList() });
        // never indexed (or unfinished): index now, in front of anything else waiting
        if (!s.LiveOnly && _db.States(s.Id).Count == 0) _indexer.Enqueue(s.Id, first: true);
    }

    /// <summary>A new search from the box: each site gets the tags in its own spelling, then the matcher looks for better matches.</summary>
    private void RunSearch(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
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
        if (same is not null) { OpenSaved(same); Toast($"That's your saved tag \"{same.Name}\"."); return; }
        Open(new ViewState { Title = text, Draft = d, Sort = _settings.DefaultSort.ToList() });
        _ = AutoMatchAsync(d, text);
    }

    /// <summary>Finds each site's spelling of the search (aliases, other names, Title Case), then searches again if any changed.</summary>
    private async Task AutoMatchAsync(SavedSearch d, string text)
    {
        var v = _current;
        if (v is null || v.Draft != d) return;
        _matching = true; BuildSiteStrip();
        try
        {
            var m = await _matcher.MatchAllAsync(text, Site.Danbooru, v.Cts.Token);
            if (_current != v) return;
            bool changed = false;
            foreach (var (site, match) in m)
            {
                _counts[site] = match.Count;
                _how[site] = match.How;
                if (d.Queries.TryGetValue(site, out var qs) && qs.Count == 1 && qs[0] != match.Query && match.Count is > 0) { qs[0] = match.Query; changed = true; }
            }
            if (changed) { Reload(keepPosition: false, rebuild: true); AppLog.Info("Each site's tags for this search: " + string.Join(" · ", d.Queries.Select(kv => $"{Sites.Name(kv.Key)} {string.Join(" | ", kv.Value)}"))); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { AppLog.Warn("Matching the search on each site didn't finish: " + e.Message); }
        finally { _matching = false; if (_current == v) BuildSiteStrip(); }
    }

    private bool _matching;
    private readonly Dictionary<Site, int?> _counts = new();
    private readonly Dictionary<Site, string> _how = new();

    // ---- loading and blending ----

    /// <summary>Gathers the posts (index and/or live), blends, filters, sorts and shows them.</summary>
    private void Reload(bool keepPosition, bool rebuild = false)
    {
        var v = _current;
        if (v is null) return;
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
                var feed = new LiveFeed(_sites, live);
                v.Feed = feed;
                feed.Changed += () => Dispatcher.BeginInvoke(() => { if (_current == v) { BuildSiteStrip(); if (!_reloadTimer.IsEnabled) _reloadTimer.Start(); } });
                _ = Task.Run(async () => { try { await feed.StartAsync(v.Cts.Token); await feed.FillAsync(150, v.Cts.Token); } catch (OperationCanceledException) { } });
            }
        }

        // indexed posts for saved tags (not when the draft has been edited: it's searched live until saved). Read in the background.
        bool useIndex = v.Draft is null || (v.Draft.Id > 0 && !DraftDiffers(v.Draft) && !v.Draft.LiveOnly);
        var ids = useIndex ? v.SearchIds.Where(id => _searches.FirstOrDefault(x => x.Id == id) is { LiveOnly: false }).ToList() : new List<long>();
        int gen = ++_loadGen;
        _readingIndex = ids.Count > 0;
        if (ids.Count > 0 && (rebuild || _allEntries.Count == 0)) { Loading.Visibility = Visibility.Visible; LoadingText.Text = "Reading the index…"; }
        Task.Run(() =>
        {
            var (p, f, added) = ids.Count > 0 ? _db.LoadSearches(ids) : (new List<Post>(), new Dictionary<string, List<long>>(), new Dictionary<string, long>());
            return (p, f, added);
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
    private bool _readingIndex;
    private List<Post> _indexed = new();
    private Dictionary<string, List<long>> _indexedFrom = new();

    /// <summary>Indexed posts plus whatever the live searches have loaded, blended (used when live results arrive).</summary>
    private void Combine(bool keepPosition)
    {
        var v = _current;
        if (v is null) return;
        var posts = v.Feed is null ? _indexed : _indexed.Concat(v.Feed.Ready()).ToList();
        _allEntries = Blend.Merge(posts, _indexedFrom);
        ApplyView(keepPosition);
    }

    /// <summary>Filters and sorts what's loaded (no fetching): used when a filter or sort changes.</summary>
    private void ApplyView(bool keepPosition)
    {
        var v = _current;
        if (v is null) return;
        var res = Blend.Apply(_allEntries, v.Filters, v.Sort, _marks, DateTime.UtcNow, _randomSeed,
            e => _indexedAt.TryGetValue(e.Best.Key, out long t) ? t : 0, e => e.FromSearches.Count > 0 ? NameOfSearch(e.FromSearches.First()) : "");
        _shown = res;
        View.ListSortKey = v.Sort.FirstOrDefault()?.Key; View.ListSortDesc = v.Sort.FirstOrDefault()?.Descending ?? true;
        View.SetItems(res.Entries, keepPosition);
        View.AnyTicked = _ticked.Count > 0;
        UpdateCount();
        UpdateNote();
        if (res.Entries.Count == 0) ShowNothingFound(); else Empty.Visibility = Visibility.Collapsed;
        Loading.Visibility = _readingIndex || v.Feed is { AllDone: false } f && f.Status.Any(st => st.Loading) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNothingFound()
    {
        var v = _current!;
        bool loading = _readingIndex || v.Feed is { AllDone: false } || (v.SearchIds.Any(id => _indexer.IsBusyWith(id)));
        if (loading) { ShowEmpty("\uE895", "Loading from the sites…"); return; }
        if (_allEntries.Count > 0) ShowEmpty("\uE71C", $"{_allEntries.Count:N0} posts, but none match the filters.", ("Clear the filters", () => { v.Filters = new FilterSet { ShowDeleted = v.Filters.ShowDeleted }; UpdateChips(); ApplyView(false); }, true));
        else if (v.IsAll && _searches.Count == 0) ShowEmptyStart();
        else if (v.SearchIds.Count == 0 && v.Draft is null) ShowEmpty("\uE8B7", "This category has no saved tags yet. Right-click a saved tag and choose Categories to add it.");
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
            var dotBtn = new Border { Width = 18, Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-4, 0, 3, 0),
                ToolTip = qs.Count == 0 ? $"Not searched on {Sites.Name(site)}: click the chip to add a tag" : switchedOff ? $"Turn {Sites.Name(site)} back on for this search" : $"Turn {Sites.Name(site)} off for this search" };
            var dot = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (off) { dot.Stroke = Ui.R("Faint"); dot.StrokeThickness = 1.2; } else dot.Fill = Ui.Brush(Sites.Colour(site));
            dotBtn.Child = dot;
            if (qs.Count > 0) dotBtn.MouseLeftButtonUp += (_, e) => { if (switchedOff) d.Off.Remove(s2); else d.Off.Add(s2); Reload(false, rebuild: true); BuildSiteStrip(); UpdateNote(); e.Handled = true; };
            row.Children.Add(dotBtn);
            row.Children.Add(new TextBlock { Text = Sites.Name(site), Foreground = off ? Ui.R("Faint") : Ui.R("Text"), VerticalAlignment = VerticalAlignment.Center });
            string label = qs.Count == 0 ? "not searched" : switchedOff ? "off" : string.Join(" | ", qs);
            row.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = problem ? Ui.R("Warn") : Ui.R("Faint") });
            string countText = off ? "" : err is not null ? "problem" : loading ? "…" : count is int c ? c.ToString("N0") : "";
            if (countText.Length > 0) row.Children.Add(new TextBlock { Text = countText, Foreground = problem ? Ui.R("Warn") : Ui.R("Sec"), Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } });
            var chip = new Border
            {
                Child = row, Background = Brushes.Transparent, BorderBrush = problem ? Ui.R("Warn") : Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Height = 28, Padding = new Thickness(10, 0, 12, 0), Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                ToolTip = (err ?? (zero ? $"{Sites.Name(site)} finds nothing for this. Click to correct the tag for {Sites.Name(site)}." : $"Click to change {Sites.Name(site)}'s tags for this search")) + (_how.TryGetValue(site, out var how) ? $"\nFound by: {how}" : "") + (status.Sum(x => x.Hidden) is int h and > 0 ? $"\n{h:N0} posts are hidden from your account by {Sites.Name(site)}." : ""),
            };
            chip.MouseEnter += (_, _) => chip.Background = Ui.R("Raised");
            chip.MouseLeave += (_, _) => chip.Background = Brushes.Transparent;
            chip.MouseLeftButtonUp += (_, e) => { if (!e.Handled) EditSiteTags(chip, d, s2); };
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
        var replace = new CheckBox { Content = "Replace the tags above (instead of adding)", Margin = new Thickness(0, 6, 0, 0), IsChecked = false };
        void Use(string tag)
        {
            var qs = d.Queries.TryGetValue(site, out var l) ? l : (d.Queries[site] = new());
            if (replace.IsChecked == true) qs.Clear();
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
        stack.Children.Add(replace);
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

    public static Brush KindBrush(TagKind k) => k switch
    {
        TagKind.Artist => Ui.Brush("#f2a65a"), TagKind.Copyright => Ui.Brush("#c38bf0"), TagKind.Character => Ui.Brush("#52d39a"), TagKind.Meta => Ui.Brush("#f2e05a"), _ => Ui.R("Text"),
    };

    // ---- search box ----

    private void OnSearchClick(object s, RoutedEventArgs e) { if (_screen != "Browse") ShowScreen("Browse"); RunSearch(SearchBox.Text); }
    private void OnSearchKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _suggestPop?.SetCurrentValue(Popup.IsOpenProperty, false); if (_screen != "Browse") ShowScreen("Browse"); RunSearch(SearchBox.Text); View.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape) { _suggestPop?.SetCurrentValue(Popup.IsOpenProperty, false); View.Focus(); e.Handled = true; }
        else if (e.Key == Key.Down && _suggestList?.Children.Count > 0) { (_suggestList.Children[0] as Button)?.Focus(); e.Handled = true; }
    }

    private CancellationTokenSource? _suggestCts;
    private Popup? _suggestPop;
    private StackPanel? _suggestList;

    /// <summary>Danbooru's suggestions for the last word typed (with post counts), so tags are spelt right.</summary>
    private async void OnSearchTyped(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _suggestCts?.Cancel();
        if (!SearchBox.IsKeyboardFocusWithin) return;
        string text = SearchBox.Text;
        string last = text.Split(' ').LastOrDefault() ?? "";
        if (last.Length < 2 || last.StartsWith('-') || TagText.IsMeta(last)) { if (_suggestPop is not null) _suggestPop.IsOpen = false; return; }
        _suggestCts = new CancellationTokenSource(); var ct = _suggestCts.Token;
        try
        {
            await Task.Delay(250, ct);
            var hits = await _sites[Site.Danbooru].SuggestAsync(last, ct);
            if (ct.IsCancellationRequested || hits.Count == 0) return;
            _suggestList ??= new StackPanel();
            _suggestList.Children.Clear();
            foreach (var h in hits.Take(10))
            {
                var b = new Button { Style = Ui.S("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 3, 6, 3) };
                var row = new DockPanel();
                var cnt = new TextBlock { Text = h.Count.ToString("N0"), Foreground = Ui.R("Faint"), Margin = new Thickness(12, 0, 0, 0) };
                DockPanel.SetDock(cnt, Dock.Right); row.Children.Add(cnt);
                row.Children.Add(new TextBlock { Text = h.Name, Foreground = KindBrush(h.Kind) });
                b.Content = row;
                string name = h.Name;
                b.Click += (_, _) =>
                {
                    var words = SearchBox.Text.Split(' ').ToList();
                    words[^1] = name;
                    SearchBox.Text = string.Join(" ", words) + " ";
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                    _suggestPop!.IsOpen = false;
                    SearchBox.Focus();
                };
                _suggestList.Children.Add(b);
            }
            if (_suggestPop is null) { _suggestPop = Ui.Pop(SearchBox, _suggestList, 420); _suggestPop.StaysOpen = false; }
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
        string? name = Ui.Ask(this, "Save as tag", "The name for this saved tag. It keeps each site's tags, the sites you turned off, and the filters and sort you have now.", d.Name, "Save tag",
            t => t.Trim().Length == 0 ? "Give it a name." : _searches.Any(x => x.Name.Equals(t.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There's already a saved tag with that name." : null);
        if (name is null) return;
        d.Name = name.Trim();
        d.Filters = v.Filters.Clone(); d.Sort = v.Sort.ToList();
        d.CreatedUtc = DateTime.UtcNow;
        // the categories it goes in
        _db.SaveSearch(d);
        AppLog.Info($"Saved tag made: {d.Name} ({string.Join(" · ", d.Queries.Select(kv => $"{Sites.Name(kv.Key)} {string.Join(" | ", kv.Value)}"))})");
        RefreshSearches();
        _indexer.Enqueue(d.Id, first: true);
        if (_categories.Count > 0) EditSearch(d, categoriesOnly: true);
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

    private void SyncScrollBar()
    {
        _syncingBar = true;
        Scroll.Maximum = View.MaxOffset; Scroll.ViewportSize = View.ActualHeight; Scroll.LargeChange = View.ActualHeight * 0.9; Scroll.SmallChange = 80; Scroll.Value = View.Offset;
        Scroll.Visibility = View.MaxOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        _syncingBar = false;
        HideHover();
    }
    private bool _syncingBar;
    private void OnScrollBar(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_syncingBar) View.Offset = e.NewValue; }
}
