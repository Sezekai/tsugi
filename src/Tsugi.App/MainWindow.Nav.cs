using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// Where you are in a tab: a screen (Queues, History, Settings…), or a Browse view (a search, a saved tag, a set) and, when it's
/// open, the picture in the viewer. Back and Forward walk these; each keeps how far down you'd scrolled and what was chosen.
/// </summary>
public sealed class Place
{
    public string Screen = "Browse";
    public ViewState? View;
    public double Offset;
    public int Selected = -1;
    /// <summary>The viewer's picture (index into the view), or -1 when the viewer isn't open here.</summary>
    public int Viewer = -1;
    /// <summary>The viewer's and the chosen picture's posts, and how many tiles there were: the place is found again by its
    /// picture, not just its number, since a view may come back with fewer tiles loaded at first.</summary>
    public string? ViewerKey, SelectedKey;
    public int Count;
    public DateTime RestoreFrom;

    public string Title => Screen != "Browse" ? Screen : View is null ? "Browse" : View.TabTitle;
    public Place Copy() => new() { Screen = Screen, View = View, Offset = Offset, Selected = Selected, Viewer = Viewer, ViewerKey = ViewerKey, SelectedKey = SelectedKey, Count = Count };
}

/// <summary>A tab: where it is, and where Back and Forward go.</summary>
public sealed class BrowseTab
{
    public readonly List<Place> Back = new();
    public readonly List<Place> Forward = new();
    public Place Here = new();
}

public partial class MainWindow
{
    private readonly List<BrowseTab> _tabs = new();
    private BrowseTab _tab = new();
    private const int HistoryDepth = 80;

    // ---- moving about ----

    /// <summary>Goes somewhere new in this tab: where you were goes on the Back list (Forward is cleared, as in a browser).</summary>
    private void Navigate(Place p)
    {
        SaveHere();
        if (!SamePlace(_tab.Here, p)) _tab.Back.Add(_tab.Here);
        _tab.Forward.Clear();
        while (_tab.Back.Count > HistoryDepth) _tab.Back.RemoveAt(0);
        ShowPlace(p);
        ReleaseOldViews();
    }

    private static bool SamePlace(Place a, Place b) => a.Screen == b.Screen && a.View == b.View && a.Viewer == b.Viewer && a.Screen != "Browse"
        || a.Screen == "Browse" && b.Screen == "Browse" && a.View == b.View && a.Viewer == b.Viewer;

    private void GoBack()
    {
        if (_tab.Back.Count == 0) return;
        SaveHere();
        var from = _tab.Here;
        _tab.Forward.Add(from);
        var to = _tab.Back[^1]; _tab.Back.RemoveAt(_tab.Back.Count - 1);
        // back from the viewer to its grid: choose the picture you were on
        if (from.Viewer >= 0 && to.View == from.View && to.Viewer < 0) to.Selected = from.Viewer;
        ShowPlace(to, revealSelected: from.Viewer >= 0);
    }

    private void GoForward()
    {
        if (_tab.Forward.Count == 0) return;
        SaveHere();
        _tab.Back.Add(_tab.Here);
        var to = _tab.Forward[^1]; _tab.Forward.RemoveAt(_tab.Forward.Count - 1);
        ShowPlace(to);
    }

    private void OnBackButton(object s, RoutedEventArgs e) => GoBack();
    private void OnForwardButton(object s, RoutedEventArgs e) => GoForward();

    /// <summary>Notes the scroll position, the chosen tile and the viewer's picture on the place being left.</summary>
    private void SaveHere()
    {
        var h = _tab.Here;
        if (h.Screen != "Browse" || h.View is null || h.View != _current) return;
        h.Offset = View.Offset;
        h.Selected = View.SelectedIndex;
        h.Viewer = ViewerOpen ? _vIndex : -1;
        h.ViewerKey = ViewerOpen && _vIndex >= 0 && _vIndex < View.Items.Count ? View.Items[_vIndex].Key : null;
        h.SelectedKey = View.SelectedIndex >= 0 && View.SelectedIndex < View.Items.Count ? View.Items[View.SelectedIndex].Key : null;
        h.Count = View.Items.Count;
    }

    private Place? _restoring;

    /// <summary>Shows a place without touching Back and Forward.</summary>
    private void ShowPlace(Place p, bool revealSelected = false)
    {
        _tab.Here = p;
        _screen = p.Screen;
        ScreenText.Text = p.Screen;
        MarkRail();
        bool browse = p.Screen == "Browse";
        BrowsePage.Visibility = browse ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Visibility = browse ? Visibility.Collapsed : Visibility.Visible;
        if (browse && p.View is not null)
        {
            PageHost.Content = null;
            if (p.View != _current) ActivateView(p.View);
            // the scroll position and choice come back once the view's tiles are there
            _restoring = p;
            p.RestoreFrom = DateTime.UtcNow;
            if (p.Viewer < 0) { CloseViewerHere(); View.Focus(); }
            RestorePosition(revealSelected);
        }
        else
        {
            CloseViewerHere();
            switch (p.Screen)
            {
                case "Queues": ShowQueues(); break;
                case "Import": ShowImport(); break;
                case "Settings": ShowSettings(); break;
                case "Look": OpenLook(); break;
                case "History": ShowHistory(); break;
                case "Manage": ShowManage(); break;
            }
        }
        UpdateNavButtons();
        BuildTabs();
    }

    /// <summary>Puts the scroll position and chosen tile back (when the view has its tiles; otherwise when they arrive).</summary>
    private void RestorePosition(bool revealSelected = false)
    {
        var p = _restoring;
        if (p is null || p.View != _current || _shownFor != _current || View.Items.Count == 0) return;
        int IndexOf(string? key) { if (key is null) return -1; for (int i = 0; i < View.Items.Count; i++) if (View.Items[i].Key == key) return i; return -1; }
        int vi = IndexOf(p.ViewerKey), si = IndexOf(p.SelectedKey);
        // the view isn't all back yet (it comes back in steps): wait for the picture, for up to 8 seconds
        bool waiting = (p.ViewerKey is not null && vi < 0 || p.SelectedKey is not null && si < 0) && View.Items.Count < p.Count;
        if (waiting && DateTime.UtcNow - p.RestoreFrom < TimeSpan.FromSeconds(8)) { if (ViewerOpen) CloseViewerHere(); _ = LoadMoreAsync(); return; }
        _restoring = null;
        if (vi < 0 && p.Viewer >= 0) vi = Math.Min(p.Viewer, View.Items.Count - 1);
        if (si < 0 && p.Selected >= 0 && p.Selected < View.Items.Count) si = p.Selected;
        View.Offset = p.Offset;
        if (si >= 0) { View.SelectedIndex = si; if (revealSelected) View.Reveal(si); }
        if (vi >= 0) { OpenViewerHere(vi); View.Reveal(vi); }
    }

    private void UpdateNavButtons()
    {
        BackBtn.IsEnabled = _tab.Back.Count > 0;
        FwdBtn.IsEnabled = _tab.Forward.Count > 0;
        BackBtn.ToolTip = _tab.Back.Count > 0 ? $"Back to {_tab.Back[^1].Title} (mouse back, Alt+←)" : "Back (mouse back, Alt+←)";
        FwdBtn.ToolTip = _tab.Forward.Count > 0 ? $"Forward to {_tab.Forward[^1].Title} (mouse forward, Alt+→)" : "Forward (mouse forward, Alt+→)";
    }

    /// <summary>Views far back in a tab's history let go of their loaded posts (they load again if you go back to them).</summary>
    private void ReleaseOldViews()
    {
        var keep = new HashSet<ViewState>();
        foreach (var t in _tabs)
        {
            if (t.Here.View is { } hv) keep.Add(hv);
            foreach (var pl in t.Back.AsEnumerable().Reverse().Take(6)) if (pl.View is { } v) keep.Add(v);
            foreach (var pl in t.Forward.AsEnumerable().Reverse().Take(3)) if (pl.View is { } v) keep.Add(v);
        }
        if (_current is not null) keep.Add(_current);
        foreach (var t in _tabs)
            foreach (var pl in t.Back.Concat(t.Forward))
                if (pl.View is { } v && !keep.Contains(v)) v.Unload();
    }

    // ---- tabs ----

    private void StartTabs()
    {
        _tab = new BrowseTab();
        _tabs.Add(_tab);
    }

    /// <summary>Opens a place in a new tab, next to this one. In the background unless asked (or set) to switch to it.</summary>
    private void OpenTab(Place p, bool? switchTo = null)
    {
        SaveHere();
        var t = new BrowseTab { Here = p };
        _tabs.Insert(_tabs.IndexOf(_tab) + 1, t);
        if (switchTo ?? _settings.SwitchToNewTabs) SwitchTab(t);
        else { BuildTabs(); Toast($"Opened \"{p.Title}\" in a new tab."); }
    }

    private void SwitchTab(BrowseTab t)
    {
        if (t == _tab) return;
        SaveHere();
        _tab = t;
        ShowPlace(t.Here);
        ReleaseOldViews();
    }

    private void CloseTab(BrowseTab t)
    {
        int i = _tabs.IndexOf(t);
        if (i < 0) return;
        if (_tabs.Count == 1) { t.Back.Clear(); t.Forward.Clear(); OpenAll(); return; }
        _tabs.RemoveAt(i);
        if (t == _tab) { _tab = _tabs[Math.Min(i, _tabs.Count - 1)]; ShowPlace(_tab.Here); }
        else BuildTabs();
        foreach (var pl in t.Back.Concat(t.Forward).Append(t.Here)) if (pl.View is { } v && v != _current) v.Unload();
        ReleaseOldViews();
    }

    private void OnNewTab(object s, RoutedEventArgs e) => NewTab();
    private void NewTab() => OpenTab(new Place { View = AllView() }, switchTo: true);

    /// <summary>The tab strip (only shown with two tabs or more): each tab's place, a × to close it (or middle-click), + for a new one.</summary>
    private void BuildTabs()
    {
        TabStrip.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_tabs.Count <= 1) return;
        TabsPanel.Children.Clear();
        foreach (var t in _tabs)
        {
            bool on = t == _tab;
            var tt = t;
            var row = new DockPanel();
            var x = new Button { Style = Ui.S("Icon"), Content = "\uE711", FontSize = 9, Width = 22, Height = 22, ToolTip = "Close this tab (Ctrl+W, or middle-click the tab)", Visibility = on ? Visibility.Visible : Visibility.Hidden };
            x.Click += (_, _) => CloseTab(tt);
            DockPanel.SetDock(x, Dock.Right); row.Children.Add(x);
            if (t.Here.Viewer >= 0) { var g = new TextBlock { Text = "\uE91B", FontFamily = Ui.Icons, FontSize = 11, Foreground = Ui.R("Faint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) }; DockPanel.SetDock(g, Dock.Left); row.Children.Add(g); }
            row.Children.Add(new TextBlock { Text = t.Here.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = on ? Ui.R("Text") : Ui.R("Sec") });
            var tab = new Border
            {
                Child = row, MinWidth = 130, MaxWidth = 230, Padding = new Thickness(14, 0, 6, 0), Margin = new Thickness(0, 0, 2, 0), Cursor = Cursors.Hand,
                Background = on ? Ui.R("Ground") : Brushes.Transparent, BorderBrush = on ? Ui.R("Line") : Brushes.Transparent, BorderThickness = new Thickness(1, 1, 1, 0),
                CornerRadius = new CornerRadius(8, 8, 0, 0), ToolTip = t.Here.Title,
            };
            var line = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Top, Background = on ? Ui.R("Accent") : Brushes.Transparent, CornerRadius = new CornerRadius(1), Margin = new Thickness(10, 0, 10, 0) };
            var g2 = new Grid(); g2.Children.Add(tab); g2.Children.Add(line);
            tab.MouseEnter += (_, _) => { if (!on) tab.Background = Ui.R("Raised"); x.Visibility = Visibility.Visible; };
            tab.MouseLeave += (_, _) => { if (!on) tab.Background = Brushes.Transparent; if (!on) x.Visibility = Visibility.Hidden; };
            tab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { CloseTab(tt); e.Handled = true; } };
            tab.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not Button) SwitchTab(tt); };
            TabsPanel.Children.Add(g2);
        }
    }

    // ---- opening things in a new tab ----

    /// <summary>Middle-click or Ctrl+click: opens in a new tab instead of here.</summary>
    private static bool WantsNewTab(MouseButtonEventArgs? e) =>
        e?.ChangedButton == MouseButton.Middle || (e?.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Control));

    /// <summary>Shows a view here, or in a new tab.</summary>
    private void Go(ViewState v, bool newTab = false, int viewer = -1)
    {
        var p = new Place { View = v, Viewer = viewer };
        if (newTab) OpenTab(p); else Navigate(p);
    }
}
