using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Tsugi.Core;
using SortKey = Tsugi.Core.SortKey;

namespace Tsugi.App;

/// <summary>The Filters and Sort pop-outs. Every change applies at once; filters combine, and every one has its opposite.</summary>
public partial class MainWindow
{
    private void FiltersPopup(FrameworkElement anchor)
    {
        var v = _current;
        if (v is null) return;
        var f = v.Filters;
        void Changed() { UpdateChips(); ApplyView(false); }

        var cols = new WrapPanel { Orientation = Orientation.Horizontal };
        StackPanel Col() { var c = new StackPanel { Width = 250, Margin = new Thickness(0, 0, 18, 0) }; cols.Children.Add(c); return c; }

        // ---- column 1: what it is ----
        var c1 = Col();
        c1.Children.Add(Ui.Head("Rating"));
        foreach (var r in new[] { Rating.General, Rating.Sensitive, Rating.Questionable, Rating.Explicit, Rating.Unknown })
        {
            var rr = r;
            c1.Children.Add(Ui.Check(r == Rating.Unknown ? "Unrated (Zerochan)" : Sites.RatingName(r), f.Ratings.Contains(r), on => { if (on) f.Ratings.Add(rr); else f.Ratings.Remove(rr); Changed(); }));
        }
        c1.Children.Add(Ui.Note("None ticked shows every rating."));
        c1.Children.Add(Ui.Head("Type"));
        foreach (var (k, label) in new[] { (MediaKind.Image, "Images"), (MediaKind.Gif, "GIFs"), (MediaKind.Video, "Videos and animations") })
        {
            var kk = k;
            c1.Children.Add(Ui.Check(label, f.Kinds.Contains(k), on => { if (on) f.Kinds.Add(kk); else f.Kinds.Remove(kk); Changed(); }));
        }
        c1.Children.Add(Ui.Head("File types"));
        var exts = new WrapPanel();
        foreach (var e in new[] { "jpg", "png", "webp", "gif", "mp4", "webm" })
        {
            var ee = e;
            exts.Children.Add(Ui.Check(e.ToUpperInvariant(), f.Extensions.Contains(e), on => { if (on) f.Extensions.Add(ee); else f.Extensions.Remove(ee); Changed(); }));
        }
        c1.Children.Add(exts);
        c1.Children.Add(Ui.Head("Shape"));
        c1.Children.Add(Choice(new[] { ("Any", (string?)null), ("Portrait", "portrait"), ("Landscape", "landscape"), ("Square", "square") }, f.Orientation, x => { f.Orientation = x; Changed(); }));

        // ---- column 2: sizes and dates ----
        var c2 = Col();
        c2.Children.Add(Ui.Head("Width (px)"));
        c2.Children.Add(Range(f.MinWidth, f.MaxWidth, (a, b) => { f.MinWidth = (int?)a; f.MaxWidth = (int?)b; Changed(); }));
        c2.Children.Add(Ui.Head("Height (px)"));
        c2.Children.Add(Range(f.MinHeight, f.MaxHeight, (a, b) => { f.MinHeight = (int?)a; f.MaxHeight = (int?)b; Changed(); }));
        c2.Children.Add(Ui.Head("Megapixels"));
        c2.Children.Add(Range(f.MinMegapixels, f.MaxMegapixels, (a, b) => { f.MinMegapixels = a; f.MaxMegapixels = b; Changed(); }));
        c2.Children.Add(Ui.Head("File size (MB)"));
        c2.Children.Add(Range(f.MinBytes / 1048576.0, f.MaxBytes / 1048576.0, (a, b) => { f.MinBytes = a is double x ? (long)(x * 1048576) : null; f.MaxBytes = b is double y ? (long)(y * 1048576) : null; Changed(); }));
        c2.Children.Add(Ui.Note("Gelbooru doesn't give file sizes, so its posts are left out of file size filters until downloaded."));
        c2.Children.Add(Ui.Head("Posted"));
        c2.Children.Add(Choice(new[] { ("Any time", (int?)null), ("Last week", 7), ("Last month", 30), ("Last 3 months", 90), ("Last 6 months", 180), ("Last year", 365) }, f.WithinDays, x => { f.WithinDays = x; Changed(); }));
        var dates = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var from = new TextBox { Text = f.PostedFrom?.ToString("yyyy-MM-dd") ?? "", Width = 100, ToolTip = "Posted on or after (year-month-day, e.g. 2025-06-01)" };
        var to = new TextBox { Text = f.PostedTo?.ToString("yyyy-MM-dd") ?? "", Width = 100, ToolTip = "Posted on or before (year-month-day)" };
        DateTime? ParseDate(string t) => DateTime.TryParse(t.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) || DateTime.TryParse(t.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out d) ? DateTime.SpecifyKind(d.Date, DateTimeKind.Utc) : null;
        void ApplyDates() { f.PostedFrom = ParseDate(from.Text); f.PostedTo = ParseDate(to.Text); Changed(); }
        from.LostFocus += (_, _) => ApplyDates(); to.LostFocus += (_, _) => ApplyDates();
        from.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyDates(); };
        to.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyDates(); };
        dates.Children.Add(Ui.WithHint(from, "From"));
        dates.Children.Add(new TextBlock { Text = "to", Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
        dates.Children.Add(Ui.WithHint(to, "To"));
        c2.Children.Add(new TextBlock { Text = "Between (year-month-day)", Foreground = Ui.R("Faint"), FontSize = Ui.Caption, Margin = new Thickness(0, 6, 0, 0) });
        c2.Children.Add(dates);
        c2.Children.Add(Ui.Head("Older than"));
        c2.Children.Add(Choice(new[] { ("Any", (int?)null), ("A month", 30), ("A year", 365), ("2 years", 730), ("5 years", 1825) }, f.OlderThanDays, x => { f.OlderThanDays = x; Changed(); }));

        // ---- column 3: popularity, sites, tags ----
        var c3 = Col();
        c3.Children.Add(Ui.Head("Score"));
        c3.Children.Add(Range(f.MinScore, f.MaxScore, (a, b) => { f.MinScore = (int?)a; f.MaxScore = (int?)b; Changed(); }));
        c3.Children.Add(Ui.Head("Favourites"));
        c3.Children.Add(Range(f.MinFavs, f.MaxFavs, (a, b) => { f.MinFavs = (int?)a; f.MaxFavs = (int?)b; Changed(); }));
        c3.Children.Add(Ui.Note("These use each site's own numbers. Sorting by them ranks each post within its own site."));
        c3.Children.Add(Ui.Head("Sites"));
        foreach (var s in Sites.All)
        {
            var ss = s;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = Sites.Name(s), Width = 80, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(Choice(new[] { ("Any", 0), ("Only", 1), ("Not", 2) }, f.OnlySites.Contains(s) ? 1 : f.NotSites.Contains(s) ? 2 : 0, x =>
            {
                f.OnlySites.Remove(ss); f.NotSites.Remove(ss);
                if (x == 1) f.OnlySites.Add(ss); else if (x == 2) f.NotSites.Add(ss);
                Changed();
            }));
            c3.Children.Add(row);
        }
        c3.Children.Add(new TextBlock { Text = "On several sites", Foreground = Ui.R("Sec"), Margin = new Thickness(0, 8, 0, 2) });
        c3.Children.Add(TriChoice(f.OnSeveralSites, "Several", "Only one", t => { f.OnSeveralSites = t; Changed(); }));
        c3.Children.Add(Ui.Head("Tags (matched on every site)"));
        c3.Children.Add(TagsBox("Must have", f.MustHaveTags, Changed));
        c3.Children.Add(TagsBox("Must not have", f.MustNotHaveTags, Changed));

        // ---- column 4: yours and the rest ----
        var c4 = Col();
        c4.Children.Add(Ui.Head("Yours"));
        void Tri3(string label, Tri cur, string yes, string no, Action<Tri> set)
        {
            c4.Children.Add(new TextBlock { Text = label, Foreground = Ui.R("Sec"), Margin = new Thickness(0, 6, 0, 2) });
            c4.Children.Add(TriChoice(cur, yes, no, t => { set(t); Changed(); }));
        }
        Tri3("Downloaded", f.Downloaded, "Yes", "No", t => f.Downloaded = t);
        Tri3("Already on your PC", f.Owned, "Have it", "Don't", t => f.Owned = t);
        Tri3("Favourited", f.Favourited, "Yes", "No", t => f.Favourited = t);
        Tri3("In a queue", f.InQueue, "Yes", "No", t => f.InQueue = t);
        Tri3("Seen", f.Seen, "Seen", "New", t => f.Seen = t);
        c4.Children.Add(Ui.Head("Other"));
        Tri3("Source link", f.HasSource, "Has one", "None", t => f.HasSource = t);
        Tri3("Parent/child set", f.HasParentOrChildren, "In one", "Not", t => f.HasParentOrChildren = t);
        var up = new TextBox { Text = f.Uploader ?? "", ToolTip = "Posted by (uploader name)", Margin = new Thickness(0, 8, 0, 0) };
        up.LostFocus += (_, _) => { f.Uploader = up.Text.Trim().Length > 0 ? up.Text.Trim() : null; Changed(); };
        c4.Children.Add(new TextBlock { Text = "Uploader", Foreground = Ui.R("Sec"), Margin = new Thickness(0, 8, 0, 0) });
        c4.Children.Add(up);
        c4.Children.Add(Ui.Check("Show deleted posts", f.ShowDeleted, on => { f.ShowDeleted = on; Changed(); }));

        var outer = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var clear = Ui.Btn("Clear all", () => { v.Filters = new FilterSet(); Changed(); }, "Ghost");
        DockPanel.SetDock(clear, Dock.Right); top.Children.Add(clear);
        top.Children.Add(Ui.Title("Filters"));
        outer.Children.Add(top);
        outer.Children.Add(cols);
        var scroll = new ScrollViewer { Content = outer, MaxHeight = Math.Max(300, ActualHeight - 220), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var pop = Ui.Pop(anchor, scroll, Math.Min(1120, Math.Max(560, ActualWidth - 200)));
        pop.Closed += (_, _) => { if (v == _current) { UpdateChips(); } };
        pop.IsOpen = true;
    }

    private UIElement Choice<T>((string label, T value)[] options, T current, Action<T> set)
    {
        // more than three choices don't fit side by side in a column: a drop-down instead
        if (options.Length > 3)
        {
            var m = Ui.Menu(options.ToList(), current, set, 230);
            m.HorizontalAlignment = HorizontalAlignment.Left; m.Margin = new Thickness(0, 2, 0, 2);
            return m;
        }
        var track = new Border { Style = Ui.S("Track"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 2) };
        var row = new WrapPanel();
        string group = Guid.NewGuid().ToString("N");
        foreach (var (label, value) in options)
        {
            var rb = new RadioButton { Content = label, Style = Ui.S("Seg"), GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
            var val = value;
            rb.Checked += (_, _) => set(val);
            row.Children.Add(rb);
        }
        track.Child = row;
        return track;
    }

    private UIElement TriChoice(Tri cur, string yes, string no, Action<Tri> set) => Choice(new[] { ("Any", Tri.Any), (yes, Tri.Yes), (no, Tri.No) }, cur, set);

    private static UIElement Range(double? lo, double? hi, Action<double?, double?> set)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var a = new TextBox { Width = 90, Text = lo?.ToString("0.##", CultureInfo.InvariantCulture) ?? "", ToolTip = "At least" };
        var b = new TextBox { Width = 90, Text = hi?.ToString("0.##", CultureInfo.InvariantCulture) ?? "", ToolTip = "At most", Margin = new Thickness(6, 0, 0, 0) };
        double? Parse(string t) => double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.TryParse(t.Trim(), out d) ? d : null;
        void Apply() => set(Parse(a.Text), Parse(b.Text));
        a.LostFocus += (_, _) => Apply(); b.LostFocus += (_, _) => Apply();
        a.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
        b.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
        row.Children.Add(a);
        row.Children.Add(new TextBlock { Text = "to", Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        row.Children.Add(b);
        return row;
    }

    private static UIElement Range(int? lo, int? hi, Action<double?, double?> set) => Range((double?)lo, (double?)hi, set);
    private static UIElement Range(long? lo, long? hi, Action<double?, double?> set) => Range((double?)lo, (double?)hi, set);

    private static UIElement TagsBox(string label, List<string> tags, Action changed)
    {
        var p = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        p.Children.Add(new TextBlock { Text = label, Foreground = Ui.R("Sec") });
        var box = new TextBox { Text = string.Join(" ", tags), ToolTip = "Tags separated by spaces; spaces or underscores, any site's spelling" };
        box.LostFocus += (_, _) => { tags.Clear(); tags.AddRange(box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)); changed(); };
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { tags.Clear(); tags.AddRange(box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)); changed(); } };
        p.Children.Add(box);
        return p;
    }

    // ---- sorting ----

    private static readonly (SortKey key, string label)[] SortKeys =
    {
        (SortKey.Posted, "Posted"), (SortKey.Score, "Score"), (SortKey.Favourites, "Favourites"), (SortKey.FileSize, "File size"), (SortKey.Width, "Width"),
        (SortKey.Height, "Height"), (SortKey.Megapixels, "Megapixels"), (SortKey.Aspect, "Shape (wide or tall)"), (SortKey.Site, "Site"), (SortKey.SavedTag, "Saved tag"),
        (SortKey.Indexed, "Recently added to Tsugi"), (SortKey.Favourited, "Last favourited (your favourites)"), (SortKey.Random, "Random"),
    };

    private void SortPopup(FrameworkElement anchor)
    {
        var v = _current;
        if (v is null) return;
        var stack = new StackPanel();
        var levels = v.Sort.ToList();
        var list = new StackPanel();
        void Apply() { SetSort(levels.ToList()); Rebuild(); }
        void Rebuild()
        {
            list.Children.Clear();
            for (int i = 0; i < levels.Count; i++)
            {
                int k = i;
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                row.Children.Add(new TextBlock { Text = i == 0 ? "Sort by" : "then by", Width = 60, Foreground = Ui.R("Sec"), VerticalAlignment = VerticalAlignment.Center });
                var x = Ui.IconBtn("\uE711", () => { levels.RemoveAt(k); if (levels.Count == 0) levels.Add(new SortLevel(SortKey.Posted, true)); Apply(); }, "Remove this level");
                DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
                var dir = new Button { Content = levels[k].Key is SortKey.Posted ? (levels[k].Descending ? "Newest first" : "Oldest first") : levels[k].Key == SortKey.Random ? "Reshuffle" : levels[k].Descending ? "Highest first" : "Lowest first", Margin = new Thickness(6, 0, 4, 0), MinWidth = 104 };
                dir.Click += (_, _) => { if (levels[k].Key == SortKey.Random) _randomSeed = Environment.TickCount; else levels[k] = levels[k] with { Descending = !levels[k].Descending }; Apply(); };
                DockPanel.SetDock(dir, Dock.Right); row.Children.Add(dir);
                row.Children.Add(Ui.Menu(SortKeys.Select(x => (x.label, x.key)).ToList(), levels[k].Key, sk => { if (sk != levels[k].Key) { levels[k] = new SortLevel(sk, sk != SortKey.Aspect); Apply(); } }, 190));
                list.Children.Add(row);
            }
        }
        Rebuild();
        stack.Children.Add(Ui.Title("Sort"));
        stack.Children.Add(list);
        var add = Ui.Btn("Add a level", () => { levels.Add(new SortLevel(SortKey.Score, true)); Apply(); }, "Ghost");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(add);
        stack.Children.Add(Ui.Head("Quick"));
        var quick = new WrapPanel();
        foreach (var (label, l) in new (string, List<SortLevel>)[]
        {
            ("Newest", new() { new(SortKey.Posted, true) }), ("Oldest", new() { new(SortKey.Posted, false) }), ("Top score", new() { new(SortKey.Score, true) }),
            ("Most favourited", new() { new(SortKey.Favourites, true) }), ("Biggest files", new() { new(SortKey.FileSize, true) }), ("Highest resolution", new() { new(SortKey.Megapixels, true) }),
            ("Random", new() { new(SortKey.Random, false) }),
        })
        {
            var ll = l;
            var b = Ui.Btn(label, () => { levels = ll.ToList(); Apply(); }); b.Margin = new Thickness(0, 0, 6, 6);
            quick.Children.Add(b);
        }
        stack.Children.Add(quick);
        stack.Children.Add(Ui.Note("Score and favourites rank each post within its own site, so every site gets a fair place. Posts with no value for the first sort are left out, and a note says how many."));
        var pop = Ui.Pop(anchor, stack, 470);
        pop.IsOpen = true;
    }
}
