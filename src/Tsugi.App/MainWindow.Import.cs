using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>One search waiting in the import review list.</summary>
public sealed class ImportRow
{
    public ImportedSearch S { get; init; } = new();
    public bool Tick { get; set; } = true;
    public Dictionary<Site, SiteMatch>? Matches { get; set; }
    public string Name { get; set; } = "";
    public string? AlreadySaved { get; set; }
}

/// <summary>
/// Import: your Danbooru saved searches, Firefox bookmarks (HTML export or JSON backup) and Boorusama backups go into one review
/// list. Tick what to keep, delete the rest, match other sites, find similar ones (keep one, merge, or keep all), then save.
/// </summary>
public partial class MainWindow
{
    private readonly List<ImportRow> _imports = new();
    private readonly List<(string what, string why)> _importSkipped = new();
    private string _importFind = "";
    private bool _labelsAsCategories = true;
    private long _importCategory = 0;

    private void OnImportButton(object s, RoutedEventArgs e) => ShowScreen("Import");

    private void ShowImport()
    {
        var dock = new DockPanel { Margin = new Thickness(24, 0, 24, 16) };

        // sources
        var sources = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        void Src(string label, Action a, string tip, bool primary = false) { var b = Ui.Btn(label, a, primary ? "Primary" : null, tip); b.Margin = new Thickness(0, 0, 8, 6); sources.Children.Add(b); }
        Src("From Danbooru", () => _ = ImportDanbooru(), "Your saved searches on Danbooru (needs your sign-in in Settings → Accounts)", _imports.Count == 0);
        Src("From a file…", ImportFile, "A Firefox bookmarks export (.html) or backup (.json), or a Boorusama backup (.zip or .json)");
        if (_imports.Count > 0) Src("Clear the list", () => { _imports.Clear(); _importSkipped.Clear(); ShowImport(); }, "Start again (nothing has been saved)");
        DockPanel.SetDock(sources, Dock.Top); dock.Children.Add(sources);

        if (_imports.Count == 0)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560 };
            empty.Children.Add(new TextBlock { Text = "\uE8B5", FontFamily = Ui.Icons, FontSize = 28, Foreground = Ui.R("Faint"), HorizontalAlignment = HorizontalAlignment.Center });
            empty.Children.Add(new TextBlock { Text = "Bring in the searches you already have. Nothing is saved until you've looked through them: you can delete, edit, match other sites and merge duplicates first.", Foreground = Ui.R("Sec"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 10) });
            empty.Children.Add(Ui.Note("Firefox: Ctrl+Shift+O → Import and Backup → Export Bookmarks to HTML (or Backup). An export of one folder works too. Boorusama: its backup file."));
            dock.Children.Add(empty);
            ShowPage("Import", "Bring in searches from Danbooru, Firefox bookmarks and Boorusama.", dock);
            return;
        }

        // the action bar
        int ticked = _imports.Count(r => r.Tick);
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Act(string label, Action a, string? style = null, string? tip = null) { var b = Ui.Btn(label, a, style, tip); b.Margin = new Thickness(0, 0, 6, 6); bar.Children.Add(b); }
        Act($"Save {ticked:N0} as saved tags", SaveImports, "Primary", "Make a saved tag for each ticked search");
        Act("Find similar…", () => FindSimilarImports(), null, "Group searches that are the same or close, then keep one, merge, or keep all");
        Act($"Match other sites ({ticked:N0})", () => _ = MatchImports(), null, "Find each ticked search's tag on the other sites (takes a few seconds each)");
        Act("Delete ticked", () =>
        {
            if (ticked == 0) return;
            if (!Dialog.Ask(this, $"Take {ticked:N0} searches off the list?", "They're only taken off this review list; nothing is saved or changed anywhere.", "Take off the list", true)) return;
            _imports.RemoveAll(r => r.Tick); ShowImport();
        }, "DangerGhost");
        Act("Tick all", () => { foreach (var r in VisibleImports()) r.Tick = true; ShowImport(); }, "Ghost");
        Act("Tick none", () => { foreach (var r in VisibleImports()) r.Tick = false; ShowImport(); }, "Ghost");
        Act("Untick already saved", () => { foreach (var r in _imports.Where(x => x.AlreadySaved is not null)) r.Tick = false; ShowImport(); }, "Ghost");
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);

        // options
        var opts = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        opts.Children.Add(Ui.Check("Turn labels and bookmark folders into categories", _labelsAsCategories, on => _labelsAsCategories = on));
        opts.Children.Add(new TextBlock { Text = "Also put them in", Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
        var options = new List<(string, long)> { ("No category", 0L) };
        options.AddRange(_categories.Select(c => (c.Name, c.Id)));
        opts.Children.Add(Ui.Menu(options, _importCategory, id => { _importCategory = id; }));
        var newCat = Ui.Btn("New category…", () => { if (NewCategory() is { } c) { _importCategory = c.Id; RefreshSearches(); ShowImport(); } }, "Ghost");
        opts.Children.Add(newCat);
        DockPanel.SetDock(opts, Dock.Top); dock.Children.Add(opts);

        var find = new TextBox { Text = _importFind, ToolTip = "Find in the list" };
        find.TextChanged += (_, _) => { _importFind = find.Text; RebuildImportList(); };
        var findBox = Ui.WithHint(find, "Find in the list");
        findBox.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(findBox, Dock.Top); dock.Children.Add(findBox);

        var summary = new TextBlock { Foreground = Ui.R("Faint"), Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        var bySource = _imports.GroupBy(r => r.S.Source).Select(g => $"{g.Count():N0} from {g.Key}");
        summary.Text = $"{_imports.Count:N0} searches ({string.Join(", ", bySource)}) · {ticked:N0} ticked · {_imports.Count(r => r.AlreadySaved is not null):N0} already saved" + (_importSkipped.Count > 0 ? $" · {Human.Count(_importSkipped.Count, "link", "links")} skipped (below)" : "");
        DockPanel.SetDock(summary, Dock.Top); dock.Children.Add(summary);

        _importList = new VList();
        RebuildImportList();
        var card = new Border { Child = _importList, Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(8) };
        dock.Children.Add(card);
        ShowPage("Import", "Look through the searches, then save the ones you want as saved tags.", dock);
    }

    private VList? _importList;

    private IEnumerable<ImportRow> VisibleImports()
    {
        string f = _importFind.Trim();
        return _imports.Where(r => f.Length == 0 || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || r.S.Raw.Contains(f, StringComparison.OrdinalIgnoreCase) || r.S.Title.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildImportList()
    {
        if (_importList is null) return;
        // only the rows on screen are made, so thousands of searches scroll smoothly
        var rows = new List<object>(VisibleImports());
        if (_importSkipped.Count > 0) { rows.Add("Skipped"); rows.AddRange(_importSkipped.Select(x => (object)$"{x.Item1}  —  {x.Item2}")); }
        var sv = _importList.Scroller; double off = sv?.VerticalOffset ?? 0;
        _importList.Set(rows, o => o switch
        {
            ImportRow r => (FrameworkElement)ImportRowView(r),
            "Skipped" => Ui.Head("Skipped"),
            string t => new TextBlock { Text = t, Foreground = Ui.R("Faint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 1, 4, 1) },
            _ => new Border(),
        });
        if (sv is not null && off > 0) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => sv.ScrollToVerticalOffset(off));
    }

    private UIElement ImportRowView(ImportRow r)
    {
        var row = new DockPanel { Margin = new Thickness(4, 3, 4, 3) };
        var tick = new CheckBox { IsChecked = r.Tick, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 8, 0) };
        tick.Click += (_, _) => r.Tick = tick.IsChecked == true;
        DockPanel.SetDock(tick, Dock.Left); row.Children.Add(tick);
        var badge = new Border { Background = Ui.Brush(Sites.Colour(r.S.Site)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
        badge.Child = new TextBlock { Text = Sites.Badge(r.S.Site), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
        DockPanel.SetDock(badge, Dock.Left); row.Children.Add(badge);
        var edit = Ui.IconBtn("\uE70F", () => EditImport(r), "Edit this search");
        edit.Width = 26; edit.Height = 26; edit.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(edit, Dock.Right); row.Children.Add(edit);
        var text = new StackPanel();
        var line = new WrapPanel();
        line.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
        if (r.S.Query != r.Name) line.Children.Add(new TextBlock { Text = r.S.Query, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 0, 10, 0) });
        if (r.AlreadySaved is { } saved) line.Children.Add(new TextBlock { Text = $"already saved as \"{saved}\"", Foreground = Ui.R("Warn"), Margin = new Thickness(0, 0, 10, 0) });
        text.Children.Add(line);
        var meta = new List<string> { r.S.Source };
        if (r.S.Labels.Count > 0) meta.Add("labels: " + string.Join(", ", r.S.Labels));
        if (r.S.ExtrasText() is { Length: > 0 } ex) meta.Add(ex);
        text.Children.Add(new TextBlock { Text = string.Join(" · ", meta), Foreground = Ui.R("Faint"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        if (r.Matches is { } m)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            foreach (var (site, mm) in m.OrderBy(x => x.Key))
            {
                bool zero = mm.Count is 0;
                var chip = new Border { Background = Ui.R("Raised"), BorderBrush = zero ? Ui.R("Warn") : Ui.R("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 6, 2), ToolTip = mm.How };
                chip.Child = new TextBlock { Text = $"{Sites.Badge(site)}  {mm.Query}  {(mm.Count is int c ? c.ToString("N0") : "?")}", FontSize = 12, Foreground = zero ? Ui.R("Warn") : Ui.R("Text") };
                wrap.Children.Add(chip);
            }
            text.Children.Add(wrap);
        }
        row.Children.Add(text);
        var b = new Border { Child = row, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 2, 4, 2) };
        b.MouseEnter += (_, _) => b.Background = Ui.R("Raised");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        return b;
    }

    private void AddImported(ImportResult res)
    {
        var have = _searches.Select(s => (s, tags: s.CanonicalTags())).ToList();
        int added = 0;
        foreach (var s in res.Searches)
        {
            var tags = s.CanonicalTags();
            var saved = have.FirstOrDefault(h => h.tags.SetEquals(tags) && tags.Count > 0).s;
            var name = s.Site == Site.Zerochan ? s.Query : TagText.ToSnake(string.Join(" ", s.Tags.Where(t => !t.StartsWith('-')))).Replace('_', ' ');
            if (name.Length == 0) name = s.Raw;
            _imports.Add(new ImportRow { S = s, Name = name, AlreadySaved = saved?.Name, Tick = saved is null });
            added++;
        }
        _importSkipped.AddRange(res.Skipped);
        Toast($"{added:N0} searches added to the list" + (res.Skipped.Count > 0 ? $", {Human.Count(res.Skipped.Count, "link", "links")} skipped (see the bottom of the list)" : "") + ".");
        AppLog.Info($"Import: {added} searches, {res.Skipped.Count} skipped.");
        ShowImport();
    }

    private async Task ImportDanbooru()
    {
        if (!_accounts[Site.Danbooru].SignedIn) { Toast("Sign in to Danbooru first (Settings → Accounts): your saved searches are private to your account.", true); ShowScreen("Settings"); return; }
        var job = new JobProgress("Reading your Danbooru saved searches", 0);
        _opJob = job;
        try { AddImported(await Importers.DanbooruSaved(_sites, CancellationToken.None)); }
        catch (Exception e) { Toast("Danbooru's saved searches couldn't be read: " + e.Message, true); }
        finally { job.Finish(); }
    }

    private void ImportFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a Firefox bookmarks export or a Boorusama backup", Filter = "Bookmarks and backups|*.html;*.htm;*.json;*.zip|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try { AddImported(Importers.FromFile(dlg.FileName)); }
        catch (Exception e) { Toast("That file couldn't be read: " + e.Message, true); }
    }

    private void EditImport(ImportRow r)
    {
        var p = new StackPanel { Width = 460 };
        p.Children.Add(Ui.Head("Name"));
        var name = new TextBox { Text = r.Name }; p.Children.Add(name);
        p.Children.Add(Ui.Head($"Search ({Sites.Name(r.S.Site)})"));
        var q = new TextBox { Text = r.S.Query }; p.Children.Add(q);
        p.Children.Add(Ui.Note("Extras like order:score or rating:g become the saved tag's filters and sort."));
        if (!Dialog.Custom(this, "Edit search", p, "Save")) return;
        var parsed = SearchText.Parse(q.Text.Trim(), r.S.Site);
        r.S.Tags = parsed.Tags; r.S.Filters = parsed.Filters; r.S.Sort = parsed.Sort; r.S.Unknown = parsed.Unknown;
        r.Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : r.Name;
        r.Matches = null;
        ShowImport();
    }

    private async Task MatchImports()
    {
        var rows = _imports.Where(r => r.Tick).ToList();
        if (rows.Count == 0) return;
        var job = new JobProgress("Matching other sites", rows.Count);
        _opJob = job;
        try
        {
            foreach (var r in rows)
            {
                job.Current = r.Name;
                try { r.Matches = await _matcher.MatchAllAsync(r.S.Query, r.S.Site, CancellationToken.None); }
                catch (Exception e) { AppLog.Warn($"Matching {r.Name}: {e.Message}"); }
                job.Step();
                if (job.Done % 5 == 0 && _screen == "Import") RebuildImportList();
            }
        }
        finally { job.Finish(); }
        _lastResult = $"Matched {rows.Count:N0} searches on the other sites; tags shown in amber found nothing there.";
        if (_screen == "Import") ShowImport();
    }

    /// <summary>The saved tag an import row becomes: its own site's search, the matched (or converted) search on the others.</summary>
    private SavedSearch ToSaved(ImportRow r)
    {
        var s = new SavedSearch { Name = r.Name, Filters = r.S.Filters.Clone(), Sort = r.S.Sort.Count > 0 ? r.S.Sort.ToList() : new() { new SortLevel(SortKey.Posted, true) }, Origin = r.S.Source + (r.S.Title.Length > 0 && r.S.Title != r.S.Query ? ": " + r.S.Title : "") };
        foreach (var site in Sites.All)
        {
            if (site == r.S.Site) { s.Queries[site] = new() { r.S.Query }; continue; }
            if (r.Matches is { } m && m.TryGetValue(site, out var mm)) { s.Queries[site] = new() { mm.Query }; if (mm.Count == 0) s.Off.Add(site); continue; }
            var tags = r.S.Tags.Where(t => !t.StartsWith('-')).Select(t => TagText.ForSite(t, site)).ToList();
            if (tags.Count > 0) s.Queries[site] = new() { TagText.JoinQuery(tags, site) };
        }
        foreach (var off in _settings.DefaultOff) s.Off.Add(off);
        return s;
    }

    private void SaveImports()
    {
        var rows = _imports.Where(r => r.Tick).ToList();
        if (rows.Count == 0) { Toast("Tick the searches to save first."); return; }
        var names = _searches.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cats = _db.Categories();
        long CategoryFor(string label)
        {
            var c = cats.FirstOrDefault(x => x.Name.Equals(label, StringComparison.OrdinalIgnoreCase));
            if (c is not null) return c.Id;
            c = new Category { Name = label, Colour = Looks.Category[cats.Count % Looks.Category.Length], Order = cats.Count };
            _db.SaveCategory(c); cats.Add(c);
            return c.Id;
        }
        int saved = 0, renamed = 0, merged = 0;
        // a search you already have (the same tags) isn't saved twice: its labels join the saved tag you have
        var have = _searches.Select(x => (x, keys: x.CanonicalTags())).Where(t => t.keys.Count > 0).ToList();
        var savedNow = new List<(SavedSearch s, HashSet<string> keys)>();
        foreach (var r in rows)
        {
            var s = ToSaved(r);
            var keys = s.CanonicalTags();
            var same = keys.Count == 0 ? null : have.Concat(savedNow).FirstOrDefault(t => t.keys.SetEquals(keys)).Item1;
            if (same is not null)
            {
                bool changed = false;
                if (_labelsAsCategories) foreach (var l in r.S.Labels.Where(l => l.Trim().Length > 0)) changed |= same.Categories.Add(CategoryFor(l.Trim()));
                if (_importCategory > 0) changed |= same.Categories.Add(_importCategory);
                if (changed) _db.SaveSearch(same);
                merged++;
                continue;
            }
            string baseName = s.Name; int n = 2;
            while (names.Contains(s.Name)) { s.Name = $"{baseName} ({n++})"; }
            if (s.Name != baseName) renamed++;
            names.Add(s.Name);
            if (_labelsAsCategories) foreach (var l in r.S.Labels.Where(l => l.Trim().Length > 0)) s.Categories.Add(CategoryFor(l.Trim()));
            if (_importCategory > 0) s.Categories.Add(_importCategory);
            _db.SaveSearch(s);
            savedNow.Add((s, keys));
            saved++;
        }
        _imports.RemoveAll(r => r.Tick);
        RefreshSearches();
        _indexer.CheckAll(_searches, TimeSpan.FromDays(Math.Max(1, _settings.FullRefreshDays)));
        string msg = $"Saved {saved:N0} saved tags" + (renamed > 0 ? $" ({renamed} renamed with a number, as their name was taken)" : "") + (merged > 0 ? $"; {merged:N0} you already had were left as they are (their labels added as collections)" : "") + ". They're being indexed in the background.";
        _lastResult = msg; Toast(msg);
        AppLog.Info(msg);
        ShowImport();
    }

    // ---- similar searches ----

    private void FindSimilarImports()
    {
        var rows = _imports.ToList();
        var resolve = ArtistResolver();
        var groups = Similar.Find(rows, r => r.S.CanonicalTags(), r => r.S.ExtrasText(), resolve);
        if (groups.Count == 0) { Toast("No similar searches in the list."); return; }
        ReviewSimilar(groups.Select(g => (g.Members.Cast<object>().ToList(), g.Links.Select(l => ((object)l.a, (object)l.b, l.why)).ToList())).ToList(),
            o => o is ImportRow r ? $"{Sites.Badge(r.S.Site)}  {r.S.Query}" + (r.S.ExtrasText() is { Length: > 0 } e ? $"  ·  {e}" : "") + $"  ·  {r.S.Source}" + (r.AlreadySaved is not null ? "  ·  already saved" : "") : "",
            keep: (keep, drop) => { foreach (var d in drop.Cast<ImportRow>()) _imports.Remove(d); },
            merge: (into, drop) =>
            {
                var target = (ImportRow)into;
                // merging rows: the kept row gains the others' labels; their sites' searches are matched when saved
                foreach (var d in drop.Cast<ImportRow>()) { foreach (var l in d.S.Labels) if (!target.S.Labels.Contains(l)) target.S.Labels.Add(l); _imports.Remove(d); }
            },
            done: ShowImport);
    }

    private void OnFindSimilar(object s, RoutedEventArgs e)
    {
        var list = _searches.ToList();
        var groups = Similar.Find(list, x => x.CanonicalTags(), x => string.Join(" ", x.Filters.Describe().Select(d => d.label)) + string.Join(",", x.Sort.Select(SearchText.SortName)), ArtistResolver());
        if (groups.Count == 0) { Toast("None of your saved tags look alike."); return; }
        ReviewSimilar(groups.Select(g => (g.Members.Cast<object>().ToList(), g.Links.Select(l => ((object)l.a, (object)l.b, l.why)).ToList())).ToList(),
            o => o is SavedSearch x ? $"{x.Name}  ·  " + string.Join("  ", Sites.All.Where(si => x.Queries.ContainsKey(si)).Select(si => $"{Sites.Badge(si)} {string.Join(" | ", x.Queries[si])}{(x.Off.Contains(si) ? " (off)" : "")}")) + (x.Filters.IsEmpty ? "" : "  ·  " + string.Join(", ", x.Filters.Describe().Select(d => d.label))) : "",
            keep: (keep, drop) => { foreach (var d in drop.Cast<SavedSearch>()) _db.DeleteSearch(d.Id); },
            merge: (into, drop) =>
            {
                var t = (SavedSearch)into;
                foreach (var d in drop.Cast<SavedSearch>())
                {
                    foreach (var (site, qs) in d.Queries)
                    {
                        var list2 = t.Queries.TryGetValue(site, out var l) ? l : (t.Queries[site] = new());
                        foreach (var q in qs) if (!list2.Contains(q)) list2.Add(q);
                        if (!d.Off.Contains(site)) t.Off.Remove(site);
                    }
                    t.Categories.UnionWith(d.Categories);
                    if (t.Filters.IsEmpty && !d.Filters.IsEmpty) t.Filters = d.Filters;
                    _db.DeleteSearch(d.Id);
                }
                _db.SaveSearch(t);
                _indexer.Enqueue(t.Id, full: true);
            },
            done: () => { RefreshSearches(); if (_current?.IsAll == true) Reload(keepPosition: true); });
    }

    /// <summary>Same-artist matching from what's already known: each saved tag's searches on different sites name the same artist.</summary>
    private Func<string, string> ArtistResolver()
    {
        var map = new Dictionary<string, string>();
        foreach (var s in _searches)
        {
            var all = s.Queries.Values.SelectMany(q => q).Select(TagText.Canonical).Distinct().ToList();
            if (all.Count < 2) continue;
            string root = all[0];
            foreach (var a in all) map.TryAdd(a, root);
        }
        return t => map.TryGetValue(t, out var r) ? r : t;
    }

    /// <summary>
    /// Goes through groups of similar searches one at a time: choose one to keep (the others go), merge them into the chosen one,
    /// or keep them all. Nothing changes while you choose: once you've been through them all (or stop, or close the window), the
    /// choices made so far are carried out together in the background, then the lists are read again once.
    /// </summary>
    private void ReviewSimilar(List<(List<object> members, List<(object a, object b, SimilarWhy why)> links)> groups, Func<object, string> describe,
        Action<object, List<object>> keep, Action<object, List<object>> merge, Action done)
    {
        var plan = new List<(int choice, object chosen, List<object> others)>();
        int idx = 0, left = 0;
        while (idx < groups.Count)
        {
            var (members, links) = groups[idx];
            var p = new StackPanel { Width = 640 };
            p.Children.Add(new TextBlock { Text = $"Group {idx + 1} of {groups.Count}" + (plan.Count > 0 ? $"  ·  {plan.Count} to change when you finish" : ""), Foreground = Ui.R("Faint") });
            foreach (var why in links.Select(l => l.why).Distinct().OrderBy(w => w))
                p.Children.Add(new TextBlock { Text = SimilarGroup<object>.Describe(why), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
            p.Children.Add(Ui.Note("Choose the one to keep. Keep one removes the others; Merge combines their searches into it. Nothing changes until you've been through them all or stop."));
            object chosen = members[0];
            string group = Guid.NewGuid().ToString("N");
            foreach (var m in members)
            {
                var rb = new RadioButton { Content = new TextBlock { Text = describe(m), TextWrapping = TextWrapping.Wrap }, GroupName = group, IsChecked = m == members[0], Margin = new Thickness(0, 4, 0, 4) };
                var mm = m; rb.Checked += (_, _) => chosen = mm;
                p.Children.Add(rb);
            }
            var choice = Dialog.Choose(this, "Similar saved tags", "", new[] { "Keep one", "Merge into it", "Keep all", "Stop and clean up" }, false, p);
            if (choice < 0 || choice == 3) break;
            if (choice is 0 or 1) plan.Add((choice, chosen, members.Where(m => m != chosen).ToList()));
            else left++;
            idx++;
        }
        int notSeen = groups.Count - idx;
        if (plan.Count == 0) { Toast($"Nothing changed ({left} left as they were" + (notSeen > 0 ? $", {notSeen} not looked at" : "") + ")."); return; }
        var job = new JobProgress("Cleaning up saved tags", plan.Count);
        _opJob = job;
        Task.Run(() =>
        {
            int n = 0;
            foreach (var (c, chosen, others) in plan)
            {
                try { if (c == 0) keep(chosen, others); else merge(chosen, others); }
                catch (Exception e) { AppLog.Warn("Cleaning up saved tags: " + e.Message); }
                job.SetDone(++n);
            }
        }).ContinueWith(_ =>
        {
            job.Finish();
            int kept = plan.Count(x => x.choice == 0), merged = plan.Count - kept;
            Toast($"Saved tags cleaned up: {kept} kept one, {merged} merged, {left} left as they were" + (notSeen > 0 ? $", {notSeen} not looked at" : "") + ".");
            done();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
