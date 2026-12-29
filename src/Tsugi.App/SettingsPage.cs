using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tsugi.Core;
using Tsugi.Data;
using Tsugi.Data.Boorus;

namespace Tsugi.App;

/// <summary>
/// Settings: accounts, searching and the index, downloads, the folders of files you already have, backups, storage (every place
/// Tsugi keeps anything, its size, open, move, clear), reset (one part at a time), and about / updates. Changes apply at once.
/// </summary>
public partial class MainWindow
{
    private Window DialogOwner => this;

    private readonly List<(string title, FrameworkElement card)> _setSections = new();
    private double _settingsScroll;
    private string _settingsPart = "Accounts";

    /// <summary>Settings: its sections listed on the left; only the one you choose is built and shown on the right (so the page
    /// opens at once, and Storage only measures folders when you look at it).</summary>
    private void ShowSettings()
    {
        var parts = new (string title, Action<Panel> build)[]
        {
            ("Accounts", AccountsSection), ("Browsing", BrowsingSection), ("Searching and the index", SearchingSection), ("Downloads", DownloadsSection),
            ("Pictures you already have", OwnedSection), ("Backup and export", BackupsSection), ("Storage", StorageSection), ("Reset", ResetSection), ("About", AboutSection),
        };
        if (!parts.Any(x => x.title == _settingsPart)) _settingsPart = parts[0].title;
        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) };
        scroll.ScrollChanged += (_, _) => _settingsScroll = scroll.VerticalOffset;
        void Build(string title)
        {
            _settingsPart = title;
            _setSections.Clear();
            stack.Children.Clear();
            parts.First(x => x.title == title).build(stack);
            scroll.ScrollToVerticalOffset(0);
        }
        var nav = new StackPanel { Margin = new Thickness(0, 2, 28, 0) };
        foreach (var (title, _) in parts)
        {
            var rb = new RadioButton { Content = title, Style = Ui.S("Tab"), GroupName = "setnav", Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, IsChecked = title == _settingsPart };
            string t = title;
            rb.Checked += (_, _) => Build(t);
            nav.Children.Add(rb);
        }
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(nav);
        Grid.SetColumn(scroll, 1); grid.Children.Add(scroll);
        double keep = _screen == "Settings" ? _settingsScroll : 0;
        Build(_settingsPart);
        ShowPage("Settings", "Changes apply at once.", grid, centred: 1240);
        if (keep > 0) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => scroll.ScrollToVerticalOffset(keep));
    }

    private StackPanel Section(Panel parent, string title, string what)
    {
        var body = new StackPanel();
        var card = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = (CornerRadius)FindResource("Rp"), Padding = new Thickness(22, 18, 22, 20), Margin = new Thickness(0, 0, 0, 14) };
        var inner = new StackPanel();
        inner.Children.Add(Ui.Title(title));
        inner.Children.Add(Ui.Note(what));
        inner.Children.Add(body);
        card.Child = inner;
        parent.Children.Add(card);
        _setSections.Add((title, card));
        return body;
    }

    // ---- browsing: tabs, the header, favourites and history ----

    private void BrowsingSection(Panel parent)
    {
        var s = Section(parent, "Browsing", "Tabs, Back and Forward, favourites and the history.");
        s.Children.Add(Ui.Check("Switch to a new tab when it opens (middle-click or Ctrl+click); otherwise it opens behind this one", _settings.SwitchToNewTabs, on => { _settings.SwitchToNewTabs = on; _settings.Save(); }));
        s.Children.Add(Ui.Check("Hide the view's name, sites and filters while scrolling down (they come back when you scroll up)", _settings.HideHeaderOnScroll, on => { _settings.HideHeaderOnScroll = on; _settings.Save(); if (!on) ShowHeader(true); }));
        s.Children.Add(Ui.Check("Favourite everything you download or add to a queue, on its site (where you're signed in to favourite)", _settings.FavouriteOnSave, on => { _settings.FavouriteOnSave = on; _settings.Save(); }));
        s.Children.Add(Ui.Check("Keep a history of searches, saved tags opened, pictures viewed, downloads and favourites", _settings.KeepHistory, on => { _settings.KeepHistory = on; _settings.Save(); }));
        var clear = Ui.Btn("Clear the history…", () => { if (Dialog.Ask(this, "Clear all the history?", "Searches, pictures viewed, downloads and favourites are forgotten from the History screen. Nothing else changes.", "Clear history", true)) Task.Run(() => _db.ClearHistory(null)); }, "DangerGhost");
        clear.HorizontalAlignment = HorizontalAlignment.Left; clear.Margin = new Thickness(0, 8, 0, 0);
        s.Children.Add(clear);
    }

    private static TextBlock Mono(string s) => new() { Text = s, FontFamily = Ui.Mono, FontSize = 12, Foreground = Ui.R("Sec"), TextWrapping = TextWrapping.Wrap };

    private FrameworkElement LabeledBox(string label, string value, Action<string> set, bool secret = false, string? tip = null)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(new TextBlock { Text = label, Width = 120, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Sec") });
        if (secret)
        {
            var pb = new PasswordBox { Password = value, ToolTip = tip };
            pb.LostFocus += (_, _) => set(pb.Password);
            row.Children.Add(pb);
        }
        else
        {
            var tb = new TextBox { Text = value, ToolTip = tip };
            tb.LostFocus += (_, _) => set(tb.Text.Trim());
            row.Children.Add(tb);
        }
        return row;
    }

    // ---- accounts ----

    private void AccountsSection(Panel parent)
    {
        var s = Section(parent, "Accounts", "Your sign-ins. Keys are stored encrypted for your Windows account only. Gelbooru needs its API key for searches; Zerochan needs your user name.");
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 4, -12, 0) };
        foreach (var site in Sites.All)
        {
            var acc = _accounts[site];
            var card = new Border { Background = Ui.R("Raised"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 6, 12, 6) };
            var p = new StackPanel();
            var head = new DockPanel();
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            void ShowStatus() { status.Text = acc.LastResult.Length == 0 ? (acc.SignedIn ? "Not checked yet" : "Not signed in") : acc.LastResult; status.Foreground = acc.LastResult == "Working" ? Ui.R("Ok") : acc.LastResult.Length == 0 ? Ui.R("Faint") : Ui.R("Warn"); }
            ShowStatus();
            DockPanel.SetDock(status, Dock.Right); head.Children.Add(status);
            var badge = new Border { Background = Ui.Brush(Sites.Colour(site)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 0, 8, 0) };
            badge.Child = new TextBlock { Text = Sites.Badge(site), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.Black };
            head.Children.Add(badge);
            head.Children.Add(new TextBlock { Text = Sites.Name(site), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(head);
            void Save() { _accounts.Save(); acc.LastResult = ""; ShowStatus(); }
            switch (site)
            {
                case Site.Danbooru:
                    p.Children.Add(LabeledBox("Login name", acc.User, v => { acc.User = v; Save(); }));
                    p.Children.Add(LabeledBox("API key", acc.Key, v => { acc.Key = v; Save(); }, secret: true, tip: "danbooru.donmai.us → My Account → API Key → Add"));
                    p.Children.Add(Ui.Note("Used for your saved searches, favourites, and searches with more than two tags (Gold accounts)."));
                    break;
                case Site.Gelbooru:
                    p.Children.Add(LabeledBox("User ID", acc.UserId, v => { acc.UserId = v; Save(); }, tip: "gelbooru.com → My Account → Options → API Access Credentials: the number after user_id="));
                    p.Children.Add(LabeledBox("API key", acc.Key, v => { acc.Key = v; Save(); }, secret: true, tip: "The long code after api_key= on the same page"));
                    p.Children.Add(LabeledBox("User name", acc.User, v => { acc.User = v; Save(); }));
                    p.Children.Add(Ui.Note("Gelbooru → My Account → Options shows both under API Access Credentials."));
                    p.Children.Add(WebSignIn(site, acc));
                    break;
                case Site.Zerochan:
                    p.Children.Add(LabeledBox("User name", acc.User, v => { acc.User = v; Save(); }, tip: "Zerochan asks every app to send your user name"));
                    p.Children.Add(WebSignIn(site, acc));
                    break;
                case Site.Yandere:
                    p.Children.Add(LabeledBox("User name", acc.User, v => { acc.User = v; Save(); }));
                    p.Children.Add(Ui.Note("Optional: yande.re is searched signed out. An account is only needed to favourite there."));
                    break;
            }
            var test = Ui.Btn("Test", async () =>
            {
                status.Text = "Checking…"; status.Foreground = Ui.R("Sec");
                string? problem = await _sites[site].TestAsync(CancellationToken.None);
                acc.LastChecked = DateTime.UtcNow; acc.LastResult = problem ?? "Working";
                _accounts.Save(); ShowStatus();
            });
            test.HorizontalAlignment = HorizontalAlignment.Left; test.Margin = new Thickness(0, 10, 0, 0);
            p.Children.Add(test);
            card.Child = p;
            grid.Children.Add(card);
        }
        s.Children.Add(grid);
    }

    /// <summary>Gelbooru's and Zerochan's APIs can't favourite, so Tsugi signs in to their websites once with your password: the
    /// site's sign-in cookie is kept (encrypted for your Windows account), the password isn't kept at all.</summary>
    private FrameworkElement WebSignIn(Site site, Account acc)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var head = new DockPanel();
        var state = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        void Show() { bool on = _sites[site].CanFavourite; state.Text = on ? "Signed in to favourite" : "Not signed in to favourite"; state.Foreground = on ? Ui.R("Ok") : Ui.R("Faint"); }
        Show();
        DockPanel.SetDock(state, Dock.Right); head.Children.Add(state);
        head.Children.Add(new TextBlock { Text = "Favouriting", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(head);
        box.Children.Add(Ui.Note($"{Sites.Name(site)}'s API can't add favourites, so Tsugi signs in to its website once. Your password is used for that sign-in only and isn't kept; the site's sign-in cookie is stored, encrypted."));
        var user = new TextBox { Text = acc.User };
        var pass = new PasswordBox();
        var r1 = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; r1.Children.Add(new TextBlock { Text = "User name", Width = 120, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Sec") }); r1.Children.Add(user);
        var r2 = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; r2.Children.Add(new TextBlock { Text = "Password", Width = 120, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Sec") }); r2.Children.Add(pass);
        box.Children.Add(r1); box.Children.Add(r2);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var go = Ui.Btn("Sign in to favourite", async () =>
        {
            if (user.Text.Trim().Length == 0 || pass.Password.Length == 0) { state.Text = "Type your user name and password first"; state.Foreground = Ui.R("Warn"); return; }
            state.Text = "Signing in…"; state.Foreground = Ui.R("Sec");
            string? problem;
            try { problem = await _sites[site].SignInWebAsync(user.Text.Trim(), pass.Password, CancellationToken.None); }
            catch (Exception e) { problem = e.Message; }
            pass.Clear();
            if (problem is null) { _accounts.Save(); Show(); Toast($"Signed in to {Sites.Name(site)}: favourites will be added there too."); }
            else { state.Text = problem; state.Foreground = Ui.R("Warn"); }
        }, "Primary");
        buttons.Children.Add(go);
        if (_sites[site].CanFavourite)
        {
            var off = Ui.Btn("Sign out", () => { acc.Cookie = ""; _accounts.Save(); Show(); }, "Ghost");
            off.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(off);
        }
        box.Children.Add(buttons);
        return box;
    }

    // ---- searching ----

    private void SearchingSection(Panel parent)
    {
        var s = Section(parent, "Searching and the index", "Saved tags keep each post's info on your PC, so filters and sorts are instant. Very big tags are searched live instead.");
        s.Children.Add(Ui.Head("Sites searched by default"));
        var sites = new WrapPanel();
        foreach (var site in Sites.All) { var ss = site; sites.Children.Add(Ui.Check(Sites.Name(site), !_settings.DefaultOff.Contains(site), on => { if (on) _settings.DefaultOff.Remove(ss); else _settings.DefaultOff.Add(ss); _settings.Save(); })); }
        s.Children.Add(sites);
        s.Children.Add(Ui.Check("When Tsugi opens, check saved tags for new posts (those not checked lately) and say how many", _settings.CheckOnStart, on => { _settings.CheckOnStart = on; _settings.Save(); }));
        s.Children.Add(SliderRow("Check each saved tag for new posts every", 1, 72, _settings.CheckEveryHours, v => $"{v:0} hours (opening a saved tag checks it at once)", v => { _settings.CheckEveryHours = (int)v; _settings.Save(); }));
        s.Children.Add(SliderRow("Live-only above", 2000, 100000, _settings.LiveOnlyAbove, v => $"{v:N0} posts on one site", v => { _settings.LiveOnlyAbove = (int)(Math.Round(v / 1000) * 1000); _indexer.LiveOnlyAbove = _settings.LiveOnlyAbove; _settings.Save(); }));
        s.Children.Add(SliderRow("Full refresh every", 1, 60, _settings.FullRefreshDays, v => $"{v:0} days (scores and tags change)", v => { _settings.FullRefreshDays = (int)v; _settings.Save(); }));
        s.Children.Add(Ui.Head("The grid and the viewer"));
        s.Children.Add(SliderRow("Hover card after", 0, 2000, _settings.HoverDelayMs, v => v < 50 ? "off" : $"{v:0} ms", v => { _settings.HoverDelayMs = (int)v; _settings.Save(); }));
        s.Children.Add(Ui.Check("Site badges on tiles", _settings.ShowSiteBadges, on => { _settings.ShowSiteBadges = on; View.ShowBadges = on; View.InvalidateVisual(); _settings.Save(); }));
        s.Children.Add(Ui.Check("Show which saved tag each picture came from, when several are shown", _settings.ShowFromTag, on => { _settings.ShowFromTag = on; View.InvalidateVisual(); _settings.Save(); }));
        s.Children.Add(Ui.Check("Load the full original in the viewer (not just the site's sample)", _settings.LoadOriginals, on => { _settings.LoadOriginals = on; _settings.Save(); }));
        s.Children.Add(SliderRow("Gap between tiles", 0, 20, _settings.Gap, v => $"{v:0} px", v => { _settings.Gap = Math.Round(v); View.Gap = _settings.Gap; _settings.Save(); }));
    }

    private FrameworkElement SliderRow(string label, double min, double max, double value, Func<double, string> show, Action<double> set)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        row.Children.Add(new TextBlock { Text = label, Width = 170, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.R("Sec") });
        var shown = new TextBlock { Text = show(value), Width = 240, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(shown, Dock.Right); row.Children.Add(shown);
        var sl = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, Width = 360 };
        sl.ValueChanged += (_, e) => { shown.Text = show(e.NewValue); set(e.NewValue); };
        row.Children.Add(sl);
        return row;
    }

    // ---- downloads ----

    private void DownloadsSection(Panel parent)
    {
        var s = Section(parent, "Downloads", "Files are saved under the same name the site's own Save As gives them, and never overwrite: a taken name gets \" (2)\". Each queue downloads to its own folder.");
        s.Children.Add(StorageRow("New queues go in", _settings.DownloadsDir, () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where new queues' folders go" };
            if (dlg.ShowDialog(this) != true) return;
            _settings.DownloadsFolder = dlg.FolderName; _settings.Save(); ShowSettings();
            Toast("New queues now go in " + dlg.FolderName + ". Existing queues keep their folders (change them in Queues).");
        }, null, size: false));
        s.Children.Add(SliderRow("Files at a time", 1, 6, _settings.ParallelDownloads, v => $"{v:0} (at most 2 from one site)", v => { _settings.ParallelDownloads = (int)v; _downloader.Parallel = _settings.ParallelDownloads; _settings.Save(); }));
        s.Children.Add(Ui.Check("Skip pictures you already have (from the folders below), and say which and why", _settings.SkipOwned, on => { _settings.SkipOwned = on; _settings.Save(); }));
        s.Children.Add(Ui.Note($"Tsugi has downloaded {_db.DownloadCount():N0} files so far."));
    }

    // ---- files you already have ----

    private void OwnedSection(Panel parent)
    {
        var s = Section(parent, "Pictures you already have", "Folders Tsugi looks through so posts you already own are marked and skipped. Danbooru, Gelbooru, Zerochan and yande.re names are recognised without reading the file; others are read once for their MD5. New files are found each time Tsugi opens.");
        foreach (var d in _db.OwnedDirs())
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var dd = d;
            var rm = Ui.Btn("Remove", () => { _db.RemoveOwnedDir(dd); _marks.Refresh(); View.InvalidateVisual(); ShowSettings(); }, "Ghost", "Stop looking in this folder (nothing on disk changes)");
            DockPanel.SetDock(rm, Dock.Right); row.Children.Add(rm);
            var open = Ui.Btn("Open", () => OpenPath(dd), "Ghost");
            DockPanel.SetDock(open, Dock.Right); row.Children.Add(open);
            row.Children.Add(new TextBlock { Text = d + (Directory.Exists(d) ? "" : "   (can't be reached: is its drive connected?)"), VerticalAlignment = VerticalAlignment.Center, Foreground = Directory.Exists(d) ? Ui.R("Text") : Ui.R("Warn"), TextTrimming = TextTrimming.CharacterEllipsis });
            s.Children.Add(row);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var add = Ui.Btn("Add a folder…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "A folder of pictures you already have", Multiselect = true };
            if (Directory.Exists(@"E:\Pictures\IMGs")) dlg.InitialDirectory = @"E:\Pictures";
            if (dlg.ShowDialog(this) != true) return;
            foreach (var f in dlg.FolderNames) _db.AddOwnedDir(f);
            _ownedScan.Start(dlg.FolderNames);
            ShowSettings();
        }, "Primary");
        buttons.Children.Add(add);
        var scan = _ownedScan.Running ? Ui.Btn("Stop looking", () => _ownedScan.Stop()) : Ui.Btn("Look for new files now", () => { _ownedScan.Start(); ShowSettings(); });
        scan.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(scan);
        s.Children.Add(buttons);
        s.Children.Add(Ui.Note($"{_db.OwnedCount():N0} files known."));
    }

    // ---- backups ----

    private void BackupsSection(Panel parent)
    {
        var s = Section(parent, "Backup and export", "One file with your saved tags, categories, filter presets, queues and download history, plus what's on your accounts: every favourite (with its post info) and saved searches. If you lose an account, you lose nothing.");
        s.Children.Add(Ui.Check("Back up automatically after Tsugi opens (keeps the last 10)", _settings.AutoBackup, on => { _settings.AutoBackup = on; _settings.Save(); }));
        s.Children.Add(Ui.Check("Include your accounts' favourites and saved searches (read slowly, once a day at most)", _settings.BackupAccounts, on => { _settings.BackupAccounts = on; _settings.Save(); }));
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
        var now = Ui.Btn("Back up now", async () =>
        {
            try { var p = await _backups.MakeAsync(_settings.BackupAccounts, App.Version, CancellationToken.None); _settings.LastAccountBackup = DateTime.UtcNow; _settings.Save(); Toast("Backed up: " + Path.GetFileName(p)); ShowSettings(); }
            catch (Exception e) { Toast("The backup failed: " + e.Message, true); }
        }, "Primary");
        buttons.Children.Add(now);
        var restore = Ui.Btn("Restore from a backup…", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a Tsugi backup", Filter = "Tsugi backups|*.zip", InitialDirectory = Directory.Exists(_backups.Folder) ? _backups.Folder : null };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                var data = Backups.Read(dlg.FileName);
                if (!Dialog.Ask(this, "Restore this backup?", $"Made {data.Made.ToLocalTime():d MMM yyyy HH:mm}: {data.SavedTags.Count} saved tags, {data.Categories.Count} categories, {data.Queues.Count} queues, {data.Accounts.Sum(a => a.Favourites.Count):N0} favourites. Ones you already have (same name) are kept as they are.", "Restore", false)) return;
                string msg = _backups.Restore(data);
                RefreshSearches(); _marks.Refresh();
                _indexer.CheckAll(_searches, TimeSpan.FromDays(_settings.FullRefreshDays), null);
                Toast(msg);
            }
            catch (Exception e) { Toast("That backup couldn't be read: " + e.Message, true); }
        });
        restore.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(restore);
        s.Children.Add(buttons);
        foreach (var f in _backups.List().Take(5)) s.Children.Add(new TextBlock { Text = $"{f.Name}  ·  {Human.Size(f.Length)}", Foreground = Ui.R("Sec"), FontSize = 12 });
    }

    // ---- storage ----

    private void StorageSection(Panel parent)
    {
        var s = Section(parent, "Storage", "Every place Tsugi keeps anything, with its size.");
        s.Children.Add(StorageRow("Settings, sign-ins, database and logs", AppPaths.Data, null, null));
        s.Children.Add(StorageRow("Thumbnails and viewer cache", _settings.CacheDir, MoveCache, () =>
        {
            if (!Dialog.Ask(this, "Clear the cache?", $"Thumbnails and viewer files are deleted ({Human.Size(DirSize(_settings.CacheDir))} comes back). They're fetched again when needed.", "Clear cache", true)) return;
            _previews.Clear(); _thumbs.Clear();
            try { if (Directory.Exists(ViewerCacheDir)) Directory.Delete(ViewerCacheDir, true); } catch { }
            View.InvalidateVisual(); ShowSettings();
        }));
        s.Children.Add(StorageRow("Downloads (new queues)", _settings.DownloadsDir, null, null));
        s.Children.Add(StorageRow("Backups", _settings.BackupsDir, () =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where backups go" };
            if (dlg.ShowDialog(this) != true) return;
            string from = _settings.BackupsDir;
            try
            {
                Directory.CreateDirectory(dlg.FolderName);
                if (Directory.Exists(from)) foreach (var f in Directory.GetFiles(from, "*.zip")) File.Copy(f, Path.Combine(dlg.FolderName, Path.GetFileName(f)), false);
                _settings.BackupsFolder = dlg.FolderName; _settings.Save(); _backups.Folder = dlg.FolderName;
                if (Directory.Exists(from)) foreach (var f in Directory.GetFiles(from, "*.zip")) if (File.Exists(Path.Combine(dlg.FolderName, Path.GetFileName(f)))) File.Delete(f);
                Toast("Backups are now in " + dlg.FolderName); ShowSettings();
            }
            catch (Exception e) { Toast("Backups couldn't be moved, so they stay where they were: " + e.Message, true); }
        }, null));
    }

    private FrameworkElement StorageRow(string what, string path, Action? move, Action? clear, bool size = true)
    {
        var box = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        var top = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var open = Ui.Btn("Open folder", () => { Directory.CreateDirectory(path); OpenPath(path); });
        open.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(open);
        if (move is not null) { var m = Ui.Btn(size ? "Move…" : "Change…", move); m.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(m); }
        if (clear is not null) { var c = Ui.Btn("Clear", clear, "DangerGhost"); c.Margin = new Thickness(6, 0, 0, 0); buttons.Children.Add(c); }
        DockPanel.SetDock(buttons, Dock.Right); top.Children.Add(buttons);
        var sizeText = new TextBlock { Text = size ? "Working out…" : "", Foreground = Ui.R("Sec"), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new TextBlock { Text = what, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        name.Children.Add(sizeText);
        top.Children.Add(name);
        box.Children.Add(top);
        box.Children.Add(Mono(path + (Directory.Exists(path) || !path.StartsWith("E:", StringComparison.OrdinalIgnoreCase) || Directory.Exists("E:\\") ? "" : "   (drive E: isn't connected)")));
        if (size) Task.Run(() => DirSize(path)).ContinueWith(t => sizeText.Text = Human.Size(t.Result), TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    private static long DirSize(string path)
    {
        try { return Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch { return 0L; } }) : 0; }
        catch { return 0; }
    }

    private JobProgress? _moveJob;

    /// <summary>Moves the cache: copies everything, checks the copy, switches, then deletes the old copy (it's Tsugi's own data).</summary>
    private void MoveCache()
    {
        if (_moveJob is { Finished: false }) { Toast("The cache is already being moved."); return; }
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where the cache goes" };
        if (dlg.ShowDialog(this) != true) return;
        string fromRoot = _settings.CacheDir, toRoot = dlg.FolderName;
        if (string.Equals(Path.GetFullPath(fromRoot).TrimEnd('\\'), Path.GetFullPath(toRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
        if (_downloader.Running || _indexer.Current is not null) { Toast("Wait for downloads and indexing to finish (or stop them) before moving the cache.", true); return; }
        var files = Directory.Exists(fromRoot) ? Directory.GetFiles(fromRoot, "*", SearchOption.AllDirectories) : Array.Empty<string>();
        var job = _moveJob = new JobProgress("Moving the cache", files.Length);
        _opJob = job;
        Task.Run(() =>
        {
            long bytes = 0;
            foreach (var f in files)
            {
                string dst = Path.Combine(toRoot, Path.GetRelativePath(fromRoot, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(f, dst, true);
                bytes += new FileInfo(f).Length;
                job.Current = Human.Size(bytes) + " copied";
                job.Step();
            }
            var copied = Directory.GetFiles(toRoot, "*", SearchOption.AllDirectories).Length;
            if (copied < files.Length) throw new IOException($"Only {copied:N0} of {files.Length:N0} files arrived");
            return bytes;
        }).ContinueWith(t =>
        {
            job.Finish();
            if (t.Exception is { } ex) { Toast("Moving the cache failed, so it stays where it was: " + ex.InnerException?.Message, true); return; }
            _settings.CacheFolder = toRoot; _settings.Save();
            _previews.MoveTo(toRoot);
            try { foreach (var sub in new[] { "thumbs", "viewer" }) { var d = Path.Combine(fromRoot, sub); if (Directory.Exists(d)) Directory.Delete(d, true); } } catch (Exception e) { AppLog.Warn("The old cache couldn't all be deleted: " + e.Message); }
            Toast($"The cache is now in {toRoot} ({Human.Size(t.Result)}).");
            if (_screen == "Settings") ShowSettings();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---- reset ----

    private void ResetSection(Panel parent)
    {
        var s = Section(parent, "Reset", "Each part on its own. Nothing here deletes your downloaded files or touches your site accounts.");
        var w = new WrapPanel();
        void R(string label, string explain, Action act) { var b = Ui.Btn(label, () => { if (Dialog.Ask(this, label + "?", explain, label, true)) act(); }, "DangerGhost"); b.Margin = new Thickness(0, 0, 8, 6); w.Children.Add(b); }
        R("Reset settings", "Every setting goes back to its default. Saved tags, queues, sign-ins and the index stay.", () =>
        {
            var fresh = new AppSettings();
            foreach (var pr in typeof(AppSettings).GetProperties().Where(x => x.CanWrite && x.CanRead)) pr.SetValue(_settings, pr.GetValue(fresh));
            _settings.Save();
            Toast("Settings reset. Some take effect the next time Tsugi opens.");
            ShowSettings();
        });
        R("Forget the index", "Tsugi forgets every saved tag's posts and fetches them again. Saved tags themselves stay.", () => { _db.ForgetIndex(); RefreshSearches(); _indexer.CheckAll(_searches, TimeSpan.FromDays(_settings.FullRefreshDays), null); Reload(false, true); Toast("The index is being rebuilt."); });
        R("Forget what you've seen", "Every post counts as new again.", () => { _marks.ForgetSeen(); BuildSide(); View.InvalidateVisual(); });
        R("Forget download history", "Tsugi forgets what it downloaded (the files stay). Pictures you have are still found through the folders above.", () => { _db.ForgetDownloads(); _marks.Refresh(); View.InvalidateVisual(); });
        R("Forget the files you have", "Tsugi forgets the files it found in your folders and looks again.", () => { _db.ForgetOwned(); _marks.Refresh(); _ownedScan.Start(); View.InvalidateVisual(); });
        R("Clear the cache", "Thumbnails and viewer files are deleted and fetched again when needed.", () => { _previews.Clear(); _thumbs.Clear(); View.InvalidateVisual(); });
        s.Children.Add(w);
    }

    // ---- about and updates ----

    private void AboutSection(Panel parent)
    {
        var s = Section(parent, "About", $"Tsugi {App.Version}: one blended view of Danbooru, Gelbooru, Zerochan and yande.re, with saved tags, categories and download queues.");
        var row = new WrapPanel();
        if (UpdateReady) row.Children.Add(Ui.Btn("Restart to update", FinishUpdate, "Primary"));
        else if (_latest is { Newer: true } r) row.Children.Add(Ui.Btn($"Update to {r.Version}", () => _ = StartUpdate(), "Primary"));
        var check = Ui.Btn(_checking ? "Checking…" : "Check for updates", () => _ = CheckForUpdate(quiet: false));
        check.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(check);
        var gh = Ui.Btn("Releases on GitHub", () => OpenPath($"https://github.com/{AppUpdates.Repo}/releases"), "Ghost");
        gh.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(gh);
        s.Children.Add(row);
        if (_checkError is { } err) s.Children.Add(Ui.Note(err));
    }
}
