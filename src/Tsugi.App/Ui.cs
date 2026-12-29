using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Documents;

namespace Tsugi.App;

/// <summary>Small building blocks for the screens made in code: pop-outs, labels, keycaps, the colour picker.</summary>
public static class Ui
{
    public static Brush R(string key) => (Brush)Application.Current.Resources[key];
    public static Style S(string key) => (Style)Application.Current.Resources[key];
    public static FontFamily Icons => (FontFamily)Application.Current.Resources["IconFont"];
    public static FontFamily Mono => (FontFamily)Application.Current.Resources["MonoFont"];
    public static double Caption => (double)Application.Current.Resources["CaptionSize"];

    /// <summary>A pop-out under <paramref name="anchor"/>: panel colour, strong border, soft shadow; closes on a click outside or Esc.</summary>
    public static Popup Pop(FrameworkElement anchor, UIElement content, double width, PlacementMode place = PlacementMode.Bottom)
    {
        var card = new Border
        {
            Child = content, Width = width, Background = R("Panel"), BorderBrush = R("Line2"), BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14, 16, 16),
        };
        TextElement.SetForeground(card, R("Text"));
        TextElement.SetFontFamily(card, (FontFamily)Application.Current.Resources["AppFont"]);
        TextElement.SetFontSize(card, (double)Application.Current.Resources["BaseSize"]);
        // not see-through: a see-through pop-up makes Windows copy every redraw back from the graphics card, which makes hovering
        // and typing in it sluggish. Windows 11 rounds its corners instead.
        var p = new Popup { Child = card, PlacementTarget = anchor, Placement = place, VerticalOffset = place == PlacementMode.Bottom ? 4 : 0, StaysOpen = false, AllowsTransparency = false, PopupAnimation = PopupAnimation.None, Focusable = true };
        p.Opened += (_, _) => Round(card);
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { p.IsOpen = false; e.Handled = true; } };
        LastPop = p;
        return p;
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Asks Windows 11 to round a window's corners (pop-ups and dialogs aren't see-through, so they can't round their own).</summary>
    public static void Round(Visual inWindow)
    {
        try
        {
            if (PresentationSource.FromVisual(inWindow) is System.Windows.Interop.HwndSource src) { int round = 3; DwmSetWindowAttribute(src.Handle, 33, ref round, 4); }
        }
        catch { }
    }

    public static void Round(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            try { var h = new System.Windows.Interop.WindowInteropHelper(w).Handle; int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); } catch { }
        };
    }

    /// <summary>The last pop-out and menu opened (for the self-test's pictures).</summary>
    public static Popup? LastPop;
    public static ContextMenu? LastMenu;

    public static TextBlock Title(string t) => new() { Text = t, FontFamily = (FontFamily)Application.Current.Resources["HeadFont"], FontSize = (double)Application.Current.Resources["TitleSize"] + 3, Margin = new Thickness(0, 0, 0, 4) };
    /// <summary>A section name: small capitals in the heading font and the accent, letters spaced out.</summary>
    public static TextBlock Label(string t) => new() { Text = Spaced(t), Style = S("Label") };
    /// <summary>"Saved tags" → "S A V E D  T A G S" with thin spaces, as WPF text has no letter spacing.</summary>
    public static string Spaced(string t) => string.Join("\u2009", t.ToUpperInvariant().Select(c => c == ' ' ? "\u2009" : c.ToString()));
    public static TextBlock Head(string t) => new() { Text = t, FontWeight = FontWeights.SemiBold, Foreground = R("Sec"), FontSize = Caption, Margin = new Thickness(0, 12, 0, 6) };
    public static TextBlock Note(string t) => new() { Text = t, Foreground = R("Faint"), FontSize = Caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
    public static TextBlock Text(string t, string brush = "Text") => new() { Text = t, Foreground = R(brush), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public static Border Keycap(string key, Color? colour = null, bool clear = false)
    {
        var b = new Border { Style = S("Keycap"), VerticalAlignment = VerticalAlignment.Center };
        if (clear) b.Background = Brushes.Transparent;
        if (colour is { } c) b.BorderBrush = new SolidColorBrush(c);
        b.Child = new TextBlock { Text = key, FontFamily = Mono, FontSize = 11, Foreground = colour is { } c2 ? new SolidColorBrush(c2) : R("Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return b;
    }

    public static Button Btn(string label, Action click, string? style = null, string? tip = null)
    {
        var b = new Button { Content = label, ToolTip = tip };
        if (style is not null) b.Style = S(style);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button IconBtn(string glyph, Action click, string tip, string? brush = null)
    {
        var b = new Button { Content = glyph, Style = S("Icon"), ToolTip = tip };
        if (brush is not null) b.Foreground = R(brush);
        b.Click += (_, _) => click();
        return b;
    }

    public static CheckBox Check(string label, bool on, Action<bool> set, string? tip = null)
    {
        var c = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 3, 14, 3), ToolTip = tip, VerticalContentAlignment = VerticalAlignment.Center };
        c.Foreground = R("Text");
        c.Click += (_, _) => set(c.IsChecked == true);
        return c;
    }

    /// <summary>A chip: a small rounded label, optionally with ✕ to clear it.</summary>
    public static Border Chip(string text, Action? clear, string? tip = null, Color? colour = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Foreground = colour is { } c ? new SolidColorBrush(c) : R("Text") });
        var b = new Border { Background = R("Raised"), BorderBrush = colour is { } c2 ? new SolidColorBrush(c2) : R("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 2, clear is null ? 10 : 4, 2), Margin = new Thickness(0, 2, 6, 2), ToolTip = tip, Child = row };
        if (clear is not null)
        {
            var x = new Button { Content = "", Style = S("Icon"), Width = 20, Height = 20, FontSize = 9, Margin = new Thickness(4, 0, 0, 0), ToolTip = "Clear this" };
            x.Click += (_, _) => clear();
            row.Children.Add(x);
        }
        return b;
    }

    /// <summary>A colour swatch button that opens the picker: the category colours, and a hex field.</summary>
    public static Button Swatch(string hex, Action<string> set, string tip = "Change the colour")
    {
        var b = new Button { Width = 22, Height = 22, Padding = new Thickness(0), ToolTip = tip, Background = Brush(hex), BorderBrush = R("Line2") };
        b.Click += (_, _) => PickColour(b, hex, h => { b.Background = Brush(h); hex = h; set(h); });
        return b;
    }

    public static SolidColorBrush Brush(string hex) { var s = new SolidColorBrush(Looks.ToColor(hex)); s.Freeze(); return s; }

    public static void PickColour(FrameworkElement anchor, string current, Action<string> set)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = "Colour", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var wrap = new WrapPanel();
        Popup? pop = null;
        foreach (var c in Looks.Category.Concat(new[] { "#52d39a", "#f2b64c", "#f0616d", "#ececee", "#7d7d84" }))
        {
            var sw = new Button { Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 6), Background = Brush(c), BorderBrush = string.Equals(c, current, StringComparison.OrdinalIgnoreCase) ? R("Text") : R("Line2"), ToolTip = c, Padding = new Thickness(0) };
            string pick = c;
            sw.Click += (_, _) => { set(pick); if (pop is not null) pop.IsOpen = false; };
            wrap.Children.Add(sw);
        }
        stack.Children.Add(wrap);
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var hexBox = new TextBox { Text = current, FontFamily = Mono, Width = 110 };
        var apply = Btn("Use", () => { }, "Primary");
        apply.Margin = new Thickness(8, 0, 0, 0);
        var err = new TextBlock { Foreground = R("Danger"), FontSize = Caption, Margin = new Thickness(0, 4, 0, 0) };
        void Use()
        {
            string h = hexBox.Text.Trim(); if (!h.StartsWith('#')) h = "#" + h;
            if (!Looks.IsColour(h)) { err.Text = "Write a colour as #rrggbb, for example #9b86ff."; return; }
            set(h.ToLowerInvariant()); if (pop is not null) pop.IsOpen = false;
        }
        apply.Click += (_, _) => Use();
        hexBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Use(); e.Handled = true; } };
        DockPanel.SetDock(apply, Dock.Right); row.Children.Add(apply);
        row.Children.Add(hexBox);
        stack.Children.Add(row);
        stack.Children.Add(err);
        pop = Pop(anchor, stack, 230);
        pop.IsOpen = true;
    }

    /// <summary>Asks for a line of text in an in-app dialog. Null when cancelled.</summary>
    public static string? Ask(Window owner, string title, string text, string value, string action, Func<string, string?>? check = null) => Dialog.AskText(owner, title, text, value, action, check);

    /// <summary>A text box with a faint hint inside it while it's empty.</summary>
    public static Grid WithHint(TextBox box, string hint)
    {
        var g = new Grid();
        // the hint starts exactly where typed text starts: the box's own left padding plus the text's caret gap
        var h = new TextBlock { Text = hint.TrimStart(), Foreground = R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(box.Padding.Left + 2, 0, 0, 0), IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        void Sync() => h.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        g.Children.Add(box); g.Children.Add(h);
        return g;
    }

    /// <summary>A drop-down in the app's own look: a button showing the choice, opening a menu of the options.</summary>
    public static Button Menu<T>(List<(string label, T value)> options, T current, Action<T> pick, double width = 0)
    {
        var text = new TextBlock { Text = options.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.value, current)).label ?? options.FirstOrDefault().label ?? "", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        var chev = new TextBlock { Text = "\uE70D", FontFamily = Icons, FontSize = 10, Margin = new Thickness(8, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chev, Dock.Right); row.Children.Add(chev); row.Children.Add(text);
        var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        if (width > 0) b.Width = width;
        b.Click += (_, _) =>
        {
            var m = new ContextMenu();
            foreach (var (label, value) in options)
            {
                var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
                var v = value; var l = label;
                mi.Click += (_, _) => { current = v; text.Text = l; pick(v); };
                m.Items.Add(mi);
            }
            m.MinWidth = b.ActualWidth; m.PlacementTarget = b; m.Placement = PlacementMode.Bottom; m.IsOpen = true; LastMenu = m;
        };
        return b;
    }

    /// <summary>A list that only builds the rows on screen (saved tags, queue items, history): fast with thousands of rows.</summary>
    public static VList List<T>(IEnumerable<T> items, Func<T, FrameworkElement> build)
    {
        var l = new VList();
        l.Set(items, build);
        return l;
    }
}

/// <summary>A scrolling list that makes rows only as they come on screen and reuses them as you scroll.</summary>
public sealed class VList : ItemsControl
{
    public sealed record Row(object Item, Func<object, FrameworkElement> Build);

    public VList()
    {
        Focusable = false;
        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        ScrollViewer.SetCanContentScroll(this, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        var sv = new FrameworkElementFactory(typeof(ScrollViewer));
        sv.SetValue(ScrollViewer.FocusableProperty, false);
        sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
        sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        Template = new ControlTemplate(typeof(VList)) { VisualTree = sv };
        ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(LazyRow)) };
    }

    public void Set<T>(IEnumerable<T> items, Func<T, FrameworkElement> build) =>
        ItemsSource = items.Select(x => new Row(x!, o => build((T)o))).ToList();

    public ScrollViewer? Scroller => VisualTreeHelper.GetChildrenCount(this) > 0 ? VisualTreeHelper.GetChild(this, 0) as ScrollViewer : null;
}

/// <summary>One row of a <see cref="VList"/>: builds its content from the row it's given (again when reused).</summary>
public sealed class LazyRow : ContentControl
{
    public LazyRow()
    {
        Focusable = false;
        DataContextChanged += (_, _) => Content = DataContext is VList.Row r ? r.Build(r.Item) : null;
    }
}
