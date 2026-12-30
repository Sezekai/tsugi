using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Tsugi.Core;
using SortKey = Tsugi.Core.SortKey;
using Tsugi.Core.Layout;

namespace Tsugi.App;

/// <summary>What the grid draws on a tile besides its picture.</summary>
[Flags]
public enum TileMark { None = 0, Downloaded = 1, Favourited = 2, Queued = 4, Owned = 8, New = 16 }

/// <summary>
/// The tiles of a blended view, in Masonry (columns of pictures in their own shapes), Grid (equal cells) or List (rows of
/// details, every column sorts). Draws only what's on screen, scrolls smoothly, tells the window which tiles were scrolled past
/// (they count as seen), and leaves clicks, keys and hovering to the window.
/// </summary>
public sealed class PostGrid : FrameworkElement
{
    public const double Pad = 12, HeaderH = 30;
    private List<Entry> _items = new();
    private MasonryResult? _layout;
    private double _offset, _target, _layoutWidth = -1;
    private bool _animating;
    private readonly List<int> _visible = new();
    private int _selected = -1, _hover = -1, _down = -1;
    private double _seenUpTo;
    private int _headerHover = -1;

    public Thumbs? Images { get; set; }
    public Func<Entry, bool>? IsTicked { get; set; }
    public Func<Entry, TileMark>? MarksOf { get; set; }
    public Func<Entry, string?>? FromLabel { get; set; }
    public bool AnyTicked { get; set; }
    public bool ShowBadges { get; set; } = true;
    public Func<Entry, Rect, ImageSource?>? Live { get; set; }
    public Action<List<(Entry e, Rect r)>>? Shown { get; set; }

    public event Action? OffsetChanged;
    public event Action<int>? Activated;
    public event Action<int, ModifierKeys>? Clicked;
    public event Action<int, Point>? ContextRequested;
    /// <summary>A tile was middle-clicked (opens it in a new tab).</summary>
    public event Action<int>? MiddleClicked;
    public event Action<double>? TileSizeChanged;
    public event Action<int>? HoverChanged;
    /// <summary>Tiles that went up past the top of the screen (seen).</summary>
    public event Action<List<Entry>>? ScrolledPast;
    /// <summary>A List column header was clicked.</summary>
    public event Action<SortKey>? HeaderClicked;
    /// <summary>Near the end: time to load more (live searches).</summary>
    public event Action? NearEnd;

    public IReadOnlyList<Entry> Items => _items;
    public int HoverIndex => _hover;
    public SortKey? ListSortKey { get; set; }
    public bool ListSortDesc { get; set; }

    private string _mode = "Masonry";
    public string Mode { get => _mode; set { if (_mode == value) return; _mode = value; Relayout(); } }
    private double _tile = 240;
    public const double MinTile = 80, MaxTile = 900;
    public double TileSize { get => _tile; set { value = Math.Clamp(value, MinTile, MaxTile); if (Math.Abs(_tile - value) < 0.5) return; _tile = value; Relayout(true); } }
    private double _gap = 6;
    public double Gap { get => _gap; set { _gap = value; Relayout(); } }

    public PostGrid()
    {
        Focusable = true; FocusVisualStyle = null; ClipToBounds = true;
        // the tiles' places only depend on the width: a change of height (the header sliding away, the window's height) only
        // moves the bottom edge, so nothing is worked out again (with half a million tiles that took a long while, every frame)
        SizeChanged += (_, e) =>
        {
            if (e.WidthChanged || _layout is null) { Relayout(true); return; }
            double clamped = Math.Clamp(_offset, 0, MaxOffset);
            if (clamped != _offset) { _offset = _target = clamped; ByLayout = true; OffsetChanged?.Invoke(); ByLayout = false; }
            InvalidateVisual();
        };
    }

    public void SetItems(List<Entry> items, bool keepPosition)
    {
        _items = items;
        _selected = Math.Min(_selected, items.Count - 1);
        _hover = -1;
        _layoutWidth = -1;
        Relayout(keepPosition);
        if (!keepPosition) { _offset = _target = 0; _seenUpTo = 0; OffsetChanged?.Invoke(); }
        InvalidateVisual();
    }

    private bool IsList => _mode == "List";
    private double RowH => Math.Clamp(_tile * 0.3, 44, 160);

    /// <summary>How many times the tiles have been laid out (the self-test checks scrolling doesn't do it).</summary>
    public int RelayoutCount { get; private set; }

    private void Relayout(bool keep = true)
    {
        RelayoutCount++;
        double width = ActualWidth - 2 * Pad;
        if (width < 40) { _layout = null; InvalidateVisual(); return; }
        int anchor = -1; double anchorDy = 0;
        if (keep && _offset > 0.5 && _layout is not null && _visible.Count > 0) { anchor = _visible[0]; if (anchor < _layout.Count) anchorDy = _layout.Y[anchor] - _offset; else anchor = -1; }
        int n = _items.Count;
        var specs = new ItemSpec[n];
        for (int i = 0; i < n; i++)
        {
            var b = _items[i].Best;
            specs[i] = new ItemSpec(b.Width > 0 && b.Height > 0 ? Math.Clamp(b.Width / (float)b.Height, 0.33f, 3f) : 1f);
        }
        float w = (float)width, gap = (float)_gap, tile = (float)_tile;
        if (IsList) _layout = ListRows.Compute(n, w, (float)RowH, (float)HeaderH, 2);
        else _layout = _mode == "Grid" ? UniformGrid.Compute(specs, w, MasonryLayout.ColumnsFor(w, tile, gap), gap, fit: true)
                                   : MasonryLayout.Compute(specs, w, MasonryLayout.ColumnsFor(w, tile, gap), gap);
        _layoutWidth = width;
        if (anchor >= 0 && anchor < _layout.Count) _offset = _target = Math.Clamp(_layout.Y[anchor] - anchorDy, 0, MaxOffset);
        else _offset = _target = Math.Clamp(_offset, 0, MaxOffset);
        ByLayout = true; OffsetChanged?.Invoke(); ByLayout = false;
        InvalidateVisual();
    }

    /// <summary>True while the offset moves because the tiles were laid out again (not because you scrolled).</summary>
    public bool ByLayout { get; private set; }

    public double ContentHeight => _layout is null ? 0 : _layout.TotalHeight + 2 * Pad;
    public double MaxOffset => Math.Max(0, ContentHeight - ActualHeight);
    public double Offset { get => _offset; set { _offset = _target = Math.Clamp(value, 0, MaxOffset); OffsetChanged?.Invoke(); InvalidateVisual(); } }

    public Rect RectOf(int i) => _layout is null || i < 0 || i >= _layout.Count ? Rect.Empty
        : new Rect(Pad + _layout.X[i], Pad + _layout.Y[i] - _offset, Math.Max(0, _layout.W[i]), Math.Max(0, _layout.H[i]));

    public int SelectedIndex
    {
        get => _selected;
        set { value = _items.Count == 0 ? -1 : Math.Clamp(value, -1, _items.Count - 1); if (_selected == value) return; _selected = value; InvalidateVisual(); }
    }

    public void Reveal(int i)
    {
        if (_layout is null || i < 0 || i >= _layout.Count) return;
        double top = Pad + _layout.Y[i] - (IsList ? HeaderH : 0), bottom = Pad + _layout.Y[i] + _layout.H[i];
        if (top - Pad < _target) ScrollTo(top - Pad);
        else if (bottom + Pad > _target + ActualHeight) ScrollTo(bottom + Pad - ActualHeight);
    }

    public int Neighbour(int from, int dx, int dy)
    {
        if (_layout is null || _layout.Count == 0) return -1;
        int n = _layout.Count;
        if (from < 0 || from >= n) return 0;
        if (IsList) { int j = from + (dy != 0 ? dy : dx); return j >= 0 && j < n ? j : -1; }
        if (dy == 0) { int i = from + dx; return i >= 0 && i < n ? i : -1; }
        double cx = _layout.X[from] + _layout.W[from] / 2, top = _layout.Y[from], bottom = top + _layout.H[from];
        int best = -1; double bestScore = double.MaxValue;
        for (int i = Math.Max(0, from - 600); i <= Math.Min(n - 1, from + 600); i++)
        {
            if (i == from || _layout.W[i] <= 0) continue;
            double ty = _layout.Y[i], tb = ty + _layout.H[i];
            if (dy > 0 ? ty < bottom - 1 : tb > top + 1) continue;
            double vd = dy > 0 ? ty - bottom : top - tb;
            double score = vd * 3 + Math.Abs(_layout.X[i] + _layout.W[i] / 2 - cx);
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    public int PageJump(int from, int dir)
    {
        if (_layout is null || from < 0) return from;
        double y = _layout.Y[from] + dir * ActualHeight * 0.9;
        int best = from; double bestD = double.MaxValue;
        for (int i = 0; i < _layout.Count; i++)
        {
            double d = Math.Abs(_layout.Y[i] - y) * 2 + Math.Abs(_layout.X[i] - _layout.X[from]);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    public int HitTest(Point p)
    {
        if (_layout is null) return -1;
        foreach (int i in _visible) if (RectOf(i).Contains(p)) return i;
        return -1;
    }

    // ---- scrolling ----
    public void ScrollBy(double dy) => ScrollTo(_target + dy);
    public void ScrollTo(double y)
    {
        _target = Math.Clamp(y, 0, MaxOffset);
        if (!_animating) { _animating = true; CompositionTarget.Rendering += Animate; }
    }
    private void Animate(object? s, EventArgs e)
    {
        double d = _target - _offset;
        if (Math.Abs(d) < 0.5) { _offset = _target; _animating = false; CompositionTarget.Rendering -= Animate; }
        else _offset += d * 0.28;
        OffsetChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { TileSize = _tile * (e.Delta > 0 ? 1.12 : 1 / 1.12); TileSizeChanged?.Invoke(_tile); }
        else ScrollBy(-e.Delta / 120.0 * Math.Max(120, ActualHeight * 0.18));
        e.Handled = true;
    }

    // ---- mouse ----
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        int h = HitTest(p);
        if (h != _hover) { _hover = h; InvalidateVisual(); HoverChanged?.Invoke(h); }
        if (IsList) { int hh = p.Y < HeaderH + Pad ? ColumnAt(p.X) : -1; if (hh != _headerHover) { _headerHover = hh; InvalidateVisual(); } }
    }
    protected override void OnMouseLeave(MouseEventArgs e) { if (_hover != -1) { _hover = -1; InvalidateVisual(); HoverChanged?.Invoke(-1); } _headerHover = -1; }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        if (IsList && p.Y < Pad + HeaderH && ColumnAt(p.X) is int c and >= 0 && Columns[c].key is SortKey k) { HeaderClicked?.Invoke(k); e.Handled = true; return; }
        _down = HitTest(p);
        if (e.ClickCount == 2 && _down >= 0) { Activated?.Invoke(_down); _down = -1; e.Handled = true; }
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        int i = HitTest(p);
        if (i >= 0 && i == _down)
        {
            // the tick box on a tile ticks, like Ctrl+click
            var r = RectOf(i);
            bool onTick = !IsList && new Rect(r.Right - 30, r.Y + 2, 28, 28).Contains(p);
            Clicked?.Invoke(i, onTick ? ModifierKeys.Control | Keyboard.Modifiers : Keyboard.Modifiers);
        }
        _down = -1;
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && HitTest(e.GetPosition(this)) is int i and >= 0) { MiddleClicked?.Invoke(i); e.Handled = true; }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        int i = HitTest(e.GetPosition(this));
        if (i >= 0) { ContextRequested?.Invoke(i, e.GetPosition(this)); e.Handled = true; }
    }

    // ---- the list's columns ----
    private static readonly (string title, double width, SortKey? key)[] Columns =
    {
        ("", 0, null), ("Sites", 96, SortKey.Site), ("Size", 110, SortKey.Megapixels), ("File", 80, SortKey.FileSize), ("Rating", 96, null),
        ("Score", 64, SortKey.Score), ("Favs", 64, SortKey.Favourites), ("Posted", 110, SortKey.Posted), ("Tags", -1, null),
    };

    private double ThumbColW => RowH * 1.4;

    private IEnumerable<(int col, double x, double w)> ColumnSpans()
    {
        double x = Pad, total = ActualWidth - 2 * Pad;
        double fixedW = ThumbColW + Columns.Skip(1).Where(c => c.width > 0).Sum(c => c.width);
        for (int c = 0; c < Columns.Length; c++)
        {
            double w = c == 0 ? ThumbColW : Columns[c].width > 0 ? Columns[c].width : Math.Max(80, total - fixedW);
            yield return (c, x, w);
            x += w;
        }
    }
    private int ColumnAt(double px) { foreach (var (c, x, w) in ColumnSpans()) if (px >= x && px < x + w) return c; return -1; }

    // ---- drawing ----
    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    private static readonly Brush LabelBack = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0, 0, 0)));
    private static readonly Typeface Face = new(new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/inter/#Inter"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface FaceBold = new(new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/inter/#Inter"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface IconFace = new("Segoe Fluent Icons");
    private static readonly Dictionary<Site, Brush> SiteBrush = Sites.All.ToDictionary(s => s, s => (Brush)Freeze(new SolidColorBrush(Looks.ToColor(Sites.Colour(s)))));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private FormattedText Text(string s, double size, Brush b, bool bold = false, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? FaceBold : Face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxW > 0) { ft.MaxTextWidth = Math.Max(1, maxW); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
        return ft;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (_layout is null || Images is null) return;
        if (Math.Abs(_layoutWidth - (ActualWidth - 2 * Pad)) > 0.5) Relayout(true);
        _layout.GetVisible((float)(_offset - Pad), (float)(_offset + ActualHeight), _visible);

        var wanted = new HashSet<string>();
        var near = new List<int>();
        _layout.GetVisible((float)(_offset - ActualHeight), (float)(_offset + 2 * ActualHeight), near);
        foreach (int i in near) wanted.Add(_items[i].Best.Key);
        Images.SetWanted(wanted);

        Brush stage = Res("Stage"), text = Res("Text"), sec = Res("Sec"), faint = Res("Faint"), accent = Res("Accent"), sel = Res("SelTint"), panel = Res("Panel"), line = Res("Line");
        double ow = Application.Current.Resources["OutlineWidth"] is double w0 ? w0 : 2;
        var accentPen = new Pen(Res("OutlineBrush"), ow); accentPen.Freeze();
        var hoverPen = new Pen(Res("Line2"), 1); hoverPen.Freeze();
        double rc = Math.Min(4, Math.Max(0, (Application.Current.Resources["RcValue"] is double rv ? rv : 6) - 1));   // pictures keep small corners even with pill buttons
        var shown = new List<(Entry, Rect)>();

        foreach (int i in _visible)
        {
            var r = RectOf(i);
            if (r.Width <= 0) continue;
            var e = _items[i];
            var marks = MarksOf?.Invoke(e) ?? TileMark.None;
            bool ticked = IsTicked?.Invoke(e) == true;
            if (IsList) { DrawRow(dc, e, r, i, marks, ticked, stage, text, sec, faint, sel, accentPen, hoverPen); continue; }
            shown.Add((e, r));
            dc.PushClip(new RectangleGeometry(r, rc, rc));
            dc.DrawRectangle(stage, null, r);
            var bmp = Live?.Invoke(e, r) ?? Images.Get(e.Best);
            if (bmp is not null) DrawFill(dc, bmp, r);
            else if (Images.Failed(e.Best)) DrawGlyph(dc, "\uE91B", r, faint);
            if (ticked) dc.DrawRectangle(sel, null, r);
            bool tickShown = ticked || AnyTicked || i == _hover;
            if (marks.HasFlag(TileMark.New) && !tickShown && r.Width > 40)
            {
                // new: a small accent dot in the top right corner, ringed so it shows on any picture
                var c = new Point(r.Right - 12, r.Y + 12);
                dc.DrawEllipse(LabelBack, null, c, 7, 7);
                dc.DrawEllipse(accent, null, c, 4, 4);
            }
            // bottom left: the sites it's on; bottom right: video length or GIF
            if (ShowBadges) DrawBadges(dc, e, r);
            var b = e.Best;
            if (b.Kind == MediaKind.Video) DrawLabel(dc, b.Duration > 0 ? Human.Clock(b.Duration) : "Video", r);
            else if (b.Kind == MediaKind.Gif) DrawLabel(dc, "GIF", r);
            DrawMarks(dc, marks, r);
            if (FromLabel?.Invoke(e) is { Length: > 0 } from && r.Width > 120) DrawFrom(dc, from, r);
            if (tickShown) DrawTick(dc, r, ticked, accent);
            dc.Pop();
            if (i == _selected) dc.DrawRoundedRectangle(null, accentPen, Rect.Inflate(r, ow * 0.75, ow * 0.75), rc + 1, rc + 1);
            else if (i == _hover) dc.DrawRoundedRectangle(null, hoverPen, Rect.Inflate(r, 0.5, 0.5), rc + 0.5, rc + 0.5);
        }
        if (IsList) DrawHeader(dc, panel, sec, line, accent);
        Shown?.Invoke(shown);

        // seen: everything that has gone up past the top
        if (_offset > _seenUpTo + 1)
        {
            var past = new List<int>();
            _layout.GetVisible((float)Math.Max(0, _seenUpTo - 3000), (float)_offset, past);
            var gone = past.Where(i => _layout.Y[i] + _layout.H[i] <= _offset).Select(i => _items[i]).ToList();
            _seenUpTo = _offset;
            if (gone.Count > 0) ScrolledPast?.Invoke(gone);
        }
        if (_offset + ActualHeight * 3 > ContentHeight) NearEnd?.Invoke();
    }

    private void DrawRow(DrawingContext dc, Entry e, Rect r, int i, TileMark marks, bool ticked, Brush stage, Brush text, Brush sec, Brush faint, Brush sel, Pen accentPen, Pen hoverPen)
    {
        if (ticked) dc.DrawRectangle(sel, null, r);
        else if (i == _hover) dc.DrawRectangle(Res("Raised"), null, r);
        var b = e.Best;
        foreach (var (c, x, w) in ColumnSpans())
        {
            var cell = new Rect(x + 4, r.Y, Math.Max(0, w - 8), r.Height);
            switch (c)
            {
                case 0:
                    dc.PushClip(new RectangleGeometry(cell, 4, 4));
                    dc.DrawRectangle(stage, null, cell);
                    if (Images!.Get(b) is { } bmp) DrawFill(dc, bmp, cell, contain: true);
                    dc.Pop();
                    if (marks.HasFlag(TileMark.New)) dc.DrawRectangle(Res("Accent"), null, new Rect(cell.X, cell.Y, 3, cell.Height));
                    break;
                case 1:
                {
                    double bx = cell.X;
                    foreach (var s in e.SitesOn) { var ft = Text(Sites.Badge(s), 10.5, Brushes.Black, true); var box = new Rect(bx, r.Y + (r.Height - 18) / 2, ft.Width + 10, 18); dc.DrawRoundedRectangle(SiteBrush[s], null, box, 4, 4); dc.DrawText(ft, new Point(box.X + 5, box.Y + (18 - ft.Height) / 2)); bx += box.Width + 4; }
                    break;
                }
                default:
                {
                    string s = c switch
                    {
                        2 => b.Width > 0 ? $"{b.Width}×{b.Height}" : "",
                        3 => e.FileSize > 0 ? Human.Size(e.FileSize) : "",
                        4 => Sites.RatingName(e.Rating),
                        5 => e.Score?.ToString("N0") ?? "",
                        6 => e.FavCount?.ToString("N0") ?? "",
                        7 => (b.DateIsEstimate ? "≈ " : "") + e.Created.ToLocalTime().ToString("d MMM yyyy"),
                        8 => string.Join(" ", b.Artists.Concat(b.Copyrights).Concat(b.Characters).Concat(b.Tags.Except(b.Artists).Except(b.Copyrights).Except(b.Characters)).Take(30)),
                        _ => "",
                    };
                    var ft = Text(s, 12.5, c == 8 ? sec : text, false, cell.Width);
                    dc.DrawText(ft, new Point(cell.X, r.Y + (r.Height - ft.Height) / 2));
                    break;
                }
            }
        }
        DrawMarks(dc, marks, new Rect(r.X, r.Y, ThumbColW + Pad, r.Height));
        if (i == _selected) dc.DrawRectangle(null, accentPen, Rect.Inflate(r, -1, -1));
    }

    private void DrawHeader(DrawingContext dc, Brush panel, Brush sec, Brush line, Brush accent)
    {
        var hr = new Rect(0, 0, ActualWidth, Pad + HeaderH);
        dc.DrawRectangle(panel, null, hr);
        dc.DrawRectangle(line, null, new Rect(0, hr.Bottom - 1, ActualWidth, 1));
        foreach (var (c, x, w) in ColumnSpans())
        {
            if (Columns[c].title.Length == 0) continue;
            bool sorted = Columns[c].key is SortKey k && ListSortKey == k;
            var ft = Text(Columns[c].title + (sorted ? (ListSortDesc ? "  ▾" : "  ▴") : ""), 12, sorted ? accent : sec, true, w - 8);
            if (c == _headerHover && Columns[c].key is not null) dc.DrawRectangle(Res("Raised"), null, new Rect(x, Pad, w, HeaderH - 2));
            dc.DrawText(ft, new Point(x + 4, Pad + (HeaderH - ft.Height) / 2));
        }
    }

    private void DrawBadges(DrawingContext dc, Entry e, Rect r)
    {
        // the sites it's on: small dark chips, so the picture stays the colour on the tile
        double x = r.X + 8, y = r.Bottom - 8 - 17;
        if (r.Width < 70) return;
        foreach (var s in e.SitesOn)
        {
            var ft = Text(Sites.Badge(s), 9.5, Brushes.White, true);
            var box = new Rect(x, y, ft.Width + 11, 17);
            if (box.Right > r.Right - 50) break;
            dc.DrawRoundedRectangle(LabelBack, null, box, 2, 2);
            dc.DrawText(ft, new Point(box.X + 5.5, box.Y + (17 - ft.Height) / 2));
            x += box.Width + 4;
        }
    }

    private void DrawMarks(DrawingContext dc, TileMark m, Rect r)
    {
        double x = r.X + 6, y = r.Y + 6;
        void Mark(string glyph, Brush fg, string tip)
        {
            var box = new Rect(x, y, 20, 20);
            dc.DrawRoundedRectangle(LabelBack, null, box, 5, 5);
            var ft = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, IconFace, 12, fg, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(box.X + (20 - ft.Width) / 2, box.Y + (20 - ft.Height) / 2));
            x += 23;
        }
        if (m.HasFlag(TileMark.Owned)) Mark("\uE8B7", Res("Ok"), "You have it");
        else if (m.HasFlag(TileMark.Downloaded)) Mark("\uE896", Res("Ok"), "Downloaded");
        if (m.HasFlag(TileMark.Favourited)) Mark("\uEB52", Res("Danger"), "Favourited");
        if (m.HasFlag(TileMark.Queued)) Mark("\uE8FD", Res("Accent"), "In a queue");
    }

    private void DrawFrom(DrawingContext dc, string s, Rect r)
    {
        var ft = Text(s, 10.5, Brushes.White, false, r.Width - 60);
        var box = new Rect(r.X + 6, r.Bottom - 6 - 17 - 21, Math.Min(ft.Width + 10, r.Width - 12), 18);
        dc.DrawRoundedRectangle(LabelBack, null, box, 4, 4);
        dc.DrawText(ft, new Point(box.X + 5, box.Y + (18 - ft.Height) / 2));
    }

    private static void DrawFill(DrawingContext dc, ImageSource bmp, Rect r, bool contain = false)
    {
        double bw = bmp.Width, bh = bmp.Height;
        if (bw <= 0 || bh <= 0) return;
        double s = contain ? Math.Min(r.Width / bw, r.Height / bh) : Math.Max(r.Width / bw, r.Height / bh);
        double w = bw * s, h = bh * s;
        double y = !contain && bh > bw * 1.5 ? r.Y : r.Y + (r.Height - h) / 2;
        dc.DrawImage(bmp, new Rect(r.X + (r.Width - w) / 2, y, w, h));
    }

    private void DrawGlyph(DrawingContext dc, string glyph, Rect r, Brush b)
    {
        var ft = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, IconFace, Math.Min(28, r.Height / 3), b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
    }

    private void DrawLabel(DrawingContext dc, string s, Rect r)
    {
        var ft = Text(s, 11, Brushes.White, true);
        double w = ft.Width + 10, h = 18;
        var box = new Rect(r.Right - w - 6, r.Bottom - h - 6, w, h);
        if (box.X < r.X + 2) return;
        dc.DrawRoundedRectangle(LabelBack, null, box, 4, 4);
        dc.DrawText(ft, new Point(box.X + 5, box.Y + (h - ft.Height) / 2));
    }

    private void DrawTick(DrawingContext dc, Rect r, bool on, Brush accent)
    {
        var box = new Rect(r.Right - 26, r.Y + 6, 20, 20);
        if (box.X < r.X) return;
        var pen = new Pen(on ? accent : Brushes.White, 1.5); pen.Freeze();
        dc.DrawRoundedRectangle(on ? accent : LabelBack, pen, box, 4, 4);
        if (!on) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(box.X + 5, box.Y + 10.5), false, false);
            ctx.LineTo(new Point(box.X + 8.5, box.Y + 14), true, false);
            ctx.LineTo(new Point(box.X + 15, box.Y + 6.5), true, false);
        }
        g.Freeze();
        var p = new Pen(Res("OnAccent"), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze();
        dc.DrawGeometry(null, p, g);
    }
}
