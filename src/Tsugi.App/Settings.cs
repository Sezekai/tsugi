using System.IO;
using System.Text.Json;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>Tsugi's settings (settings.json in the data folder). Changes apply straight away and are saved at once.</summary>
public sealed class AppSettings
{
    public string CacheFolder { get; set; } = "";
    public string DownloadsFolder { get; set; } = "";
    public string BackupsFolder { get; set; } = "";
    /// <summary>The folder the Save As dialog opened in last.</summary>
    public string LastSaveFolder { get; set; } = "";

    // how the grid looks
    public string Layout { get; set; } = "Masonry";       // Masonry, Grid, List
    public double TileSize { get; set; } = 240;
    public double Gap { get; set; } = 6;
    public bool ShowSiteBadges { get; set; } = true;
    public bool ShowFromTag { get; set; } = true;
    public int HoverDelayMs { get; set; } = 500;
    public bool AnimateGifs { get; set; } = true;
    /// <summary>The view's name, the sites and the filters slide away while you scroll down, and come back when you scroll up.</summary>
    public bool HideHeaderOnScroll { get; set; } = true;
    /// <summary>Middle-click and Ctrl+click open a new tab; this switches to it at once (otherwise it opens behind).</summary>
    public bool SwitchToNewTabs { get; set; }
    /// <summary>How tall the strip of pools and parent/child pictures is in the viewer.</summary>
    public double StripHeight { get; set; } = 200;   // the sets strip's width (it was a height before it moved to the left)

    // the window
    public double? WinLeft { get; set; }
    public double? WinTop { get; set; }
    public double WinWidth { get; set; } = 1440;
    public double WinHeight { get; set; } = 900;
    public bool WinMax { get; set; } = true;
    public bool RailHidden { get; set; }
    public double SidebarWidth { get; set; } = 260;
    public bool SidebarHidden { get; set; }

    // the viewer
    public bool ViewerPanel { get; set; } = true;
    public bool ViewerNotes { get; set; } = true;
    public int Volume { get; set; } = 80;
    public bool ViewerMuted { get; set; }
    public bool LoadOriginals { get; set; } = true;

    // searching and the index
    public List<SortLevel> DefaultSort { get; set; } = new() { new SortLevel(SortKey.Posted, true) };
    public HashSet<Site> DefaultOff { get; set; } = new();
    public int LiveOnlyAbove { get; set; } = 20000;
    public int FullRefreshDays { get; set; } = 30;
    /// <summary>Hours between checks of a saved tag for new posts (opening the saved tag checks it at once).</summary>
    public int CheckEveryHours { get; set; } = 12;
    public bool CheckOnStart { get; set; } = true;
    public List<FilterPreset> Presets { get; set; } = new();

    // downloads
    public int ParallelDownloads { get; set; } = 3;
    public bool SkipOwned { get; set; } = true;
    /// <summary>Anything downloaded or added to a queue is also favourited on its site (where you're signed in to favourite).</summary>
    public bool FavouriteOnSave { get; set; } = true;
    public bool SideCollectionsOpen { get; set; } = true;
    public bool SideTagsOpen { get; set; } = true;
    /// <summary>The sidebar's saved tags narrowed to one collection (0: all).</summary>
    public long SideCollection { get; set; }
    /// <summary>Queues whose pictures aren't favourited when added (set on the queue's page).</summary>
    public HashSet<long> NoFavouriteQueues { get; set; } = new();
    /// <summary>The queue named Average was set not to favourite (done once).</summary>
    public bool AverageNoFavSet { get; set; }
    /// <summary>History: what to keep (searches, pictures viewed, downloads…).</summary>
    public bool KeepHistory { get; set; } = true;

    // backups
    public bool AutoBackup { get; set; } = true;
    public bool BackupAccounts { get; set; } = true;
    public DateTime? LastAccountBackup { get; set; }

    /// <summary>The version that ran last time, to say "Updated to X" once after an update.</summary>
    public string LastVersion { get; set; } = "";
    /// <summary>Unclean exits in a row (safe mode after two).</summary>
    public int UncleanExits { get; set; }

    public string CacheDir => string.IsNullOrWhiteSpace(CacheFolder) ? AppPaths.DefaultCache : CacheFolder;
    public string DownloadsDir => string.IsNullOrWhiteSpace(DownloadsFolder) ? AppPaths.DefaultDownloads : DownloadsFolder;
    public string BackupsDir => string.IsNullOrWhiteSpace(BackupsFolder) ? AppPaths.DefaultBackups : BackupsFolder;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Json) ?? new AppSettings();
        }
        catch (Exception e) { AppLog.Warn("Settings couldn't be read, so the defaults are used: " + e.Message); }
        return new AppSettings();
    }

    public void Save()
    {
        try { AppPaths.WriteAtomic(AppPaths.SettingsFile, JsonSerializer.Serialize(this, Json)); }
        catch (Exception e) { AppLog.Error("Settings couldn't be saved: " + e.Message); }
    }
}

/// <summary>A named set of filters and sorts to reuse.</summary>
public sealed class FilterPreset
{
    public string Name { get; set; } = "";
    public FilterSet Filters { get; set; } = new();
    public List<SortLevel> Sort { get; set; } = new();
}
