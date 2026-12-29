namespace Tsugi.Core;

/// <summary>What a sort can order by. Each can be reversed and stacked (first by, then by).</summary>
public enum SortKey
{
    Posted = 0, Score = 1, Favourites = 2, FileSize = 3, Width = 4, Height = 5, Megapixels = 6, Aspect = 7,
    Site = 8, SavedTag = 9, Indexed = 10, Random = 11,
    /// <summary>Your favourites, the one you favourited last first (each site's own order).</summary>
    Favourited = 12,
}

public sealed record SortLevel(SortKey Key, bool Descending);

/// <summary>A filter that can be on, off, or its opposite (Favourite / Not favourite).</summary>
public enum Tri { Any = 0, Yes = 1, No = 2 }

/// <summary>
/// Every filter Tsugi offers. Unset (null, empty or <see cref="Tri.Any"/>) means "don't filter on this". Kept as plain data so a
/// saved tag, a preset or a category can store it as JSON.
/// </summary>
public sealed class FilterSet
{
    public HashSet<Rating> Ratings { get; set; } = new();          // empty: all
    public int? MinWidth { get; set; }
    public int? MaxWidth { get; set; }
    public int? MinHeight { get; set; }
    public int? MaxHeight { get; set; }
    public double? MinMegapixels { get; set; }
    public double? MaxMegapixels { get; set; }
    public long? MinBytes { get; set; }
    public long? MaxBytes { get; set; }
    /// <summary>"portrait", "landscape", "square" or null.</summary>
    public string? Orientation { get; set; }
    public double? MinAspect { get; set; }
    public double? MaxAspect { get; set; }
    public HashSet<MediaKind> Kinds { get; set; } = new();          // empty: all
    public HashSet<string> Extensions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime? PostedFrom { get; set; }                       // UTC, inclusive
    public DateTime? PostedTo { get; set; }                         // UTC, inclusive (to the end of that day)
    /// <summary>Within the last so many days (7, 30, 90, 365…), or null.</summary>
    public int? WithinDays { get; set; }
    /// <summary>Older than so many days, or null.</summary>
    public int? OlderThanDays { get; set; }
    public int? MinScore { get; set; }
    public int? MaxScore { get; set; }
    public int? MinFavs { get; set; }
    public int? MaxFavs { get; set; }
    public HashSet<Site> OnlySites { get; set; } = new();           // empty: all
    public HashSet<Site> NotSites { get; set; } = new();
    /// <summary>Yes: only pictures on several sites; No: only pictures on one.</summary>
    public Tri OnSeveralSites { get; set; }
    public List<string> MustHaveTags { get; set; } = new();
    public List<string> MustNotHaveTags { get; set; } = new();
    public Tri Downloaded { get; set; }
    public Tri Favourited { get; set; }
    public Tri InQueue { get; set; }
    public Tri Owned { get; set; }
    public Tri Seen { get; set; }
    public Tri HasSource { get; set; }
    public Tri HasParentOrChildren { get; set; }
    public string? Uploader { get; set; }
    /// <summary>Deleted posts are hidden unless this is on.</summary>
    public bool ShowDeleted { get; set; }

    public FilterSet Clone() => System.Text.Json.JsonSerializer.Deserialize<FilterSet>(System.Text.Json.JsonSerializer.Serialize(this))!;

    public bool IsEmpty => Describe().Count == 0;

    /// <summary>One short label per filter in use, for the pills above the grid, with an action that clears it.</summary>
    public List<(string label, Action<FilterSet> clear)> Describe()
    {
        var l = new List<(string, Action<FilterSet>)>();
        if (Ratings.Count > 0) l.Add((string.Join(", ", Ratings.OrderBy(r => r).Select(Sites.RatingName)), f => f.Ratings.Clear()));
        if (MinWidth.HasValue || MaxWidth.HasValue) l.Add(("Width " + Range(MinWidth, MaxWidth, " px"), f => { f.MinWidth = f.MaxWidth = null; }));
        if (MinHeight.HasValue || MaxHeight.HasValue) l.Add(("Height " + Range(MinHeight, MaxHeight, " px"), f => { f.MinHeight = f.MaxHeight = null; }));
        if (MinMegapixels.HasValue || MaxMegapixels.HasValue) l.Add(("Megapixels " + Range(MinMegapixels, MaxMegapixels, ""), f => { f.MinMegapixels = f.MaxMegapixels = null; }));
        if (MinBytes.HasValue || MaxBytes.HasValue) l.Add(("File size " + SizeRange(MinBytes, MaxBytes), f => { f.MinBytes = f.MaxBytes = null; }));
        if (Orientation is { } o) l.Add((char.ToUpper(o[0]) + o[1..], f => f.Orientation = null));
        if (MinAspect.HasValue || MaxAspect.HasValue) l.Add(("Aspect " + Range(MinAspect, MaxAspect, ""), f => { f.MinAspect = f.MaxAspect = null; }));
        if (Kinds.Count > 0) l.Add((string.Join(", ", Kinds.OrderBy(k => k).Select(k => k switch { MediaKind.Gif => "GIFs", MediaKind.Video => "Videos", _ => "Images" })), f => f.Kinds.Clear()));
        if (Extensions.Count > 0) l.Add((string.Join(", ", Extensions.Select(e => e.ToUpperInvariant())), f => f.Extensions.Clear()));
        if (PostedFrom.HasValue || PostedTo.HasValue) l.Add(("Posted " + (PostedFrom?.ToString("d MMM yyyy") ?? "…") + " – " + (PostedTo?.ToString("d MMM yyyy") ?? "now"), f => { f.PostedFrom = f.PostedTo = null; }));
        if (WithinDays is int wd) l.Add(("Last " + DaysName(wd), f => f.WithinDays = null));
        if (OlderThanDays is int od) l.Add(("Older than " + DaysName(od), f => f.OlderThanDays = null));
        if (MinScore.HasValue || MaxScore.HasValue) l.Add(("Score " + Range(MinScore, MaxScore, ""), f => { f.MinScore = f.MaxScore = null; }));
        if (MinFavs.HasValue || MaxFavs.HasValue) l.Add(("Favourites " + Range(MinFavs, MaxFavs, ""), f => { f.MinFavs = f.MaxFavs = null; }));
        if (OnlySites.Count > 0) l.Add(("Only " + string.Join(", ", OnlySites.Select(Sites.Name)), f => f.OnlySites.Clear()));
        if (NotSites.Count > 0) l.Add(("Not " + string.Join(", ", NotSites.Select(Sites.Name)), f => f.NotSites.Clear()));
        if (OnSeveralSites != Tri.Any) l.Add((OnSeveralSites == Tri.Yes ? "On several sites" : "On one site", f => f.OnSeveralSites = Tri.Any));
        if (MustHaveTags.Count > 0) l.Add(("With " + string.Join(" ", MustHaveTags), f => f.MustHaveTags.Clear()));
        if (MustNotHaveTags.Count > 0) l.Add(("Without " + string.Join(" ", MustNotHaveTags), f => f.MustNotHaveTags.Clear()));
        AddTri(l, Downloaded, "Downloaded", "Not downloaded", f => f.Downloaded = Tri.Any);
        AddTri(l, Favourited, "Favourited", "Not favourited", f => f.Favourited = Tri.Any);
        AddTri(l, InQueue, "In a queue", "Not in a queue", f => f.InQueue = Tri.Any);
        AddTri(l, Owned, "Already have", "Don't have yet", f => f.Owned = Tri.Any);
        AddTri(l, Seen, "Seen", "New", f => f.Seen = Tri.Any);
        AddTri(l, HasSource, "Has a source", "No source", f => f.HasSource = Tri.Any);
        AddTri(l, HasParentOrChildren, "In a parent/child set", "Not in a set", f => f.HasParentOrChildren = Tri.Any);
        if (!string.IsNullOrWhiteSpace(Uploader)) l.Add(("Uploader " + Uploader, f => f.Uploader = null));
        if (ShowDeleted) l.Add(("Showing deleted", f => f.ShowDeleted = false));
        return l;
    }

    private static void AddTri(List<(string, Action<FilterSet>)> l, Tri t, string yes, string no, Action<FilterSet> clear)
    { if (t != Tri.Any) l.Add((t == Tri.Yes ? yes : no, clear)); }

    private static string Range<T>(T? lo, T? hi, string unit) where T : struct =>
        lo.HasValue && hi.HasValue ? $"{lo}–{hi}{unit}" : lo.HasValue ? $"≥ {lo}{unit}" : $"≤ {hi}{unit}";

    private static string SizeRange(long? lo, long? hi) =>
        lo.HasValue && hi.HasValue ? $"{Human.Size(lo.Value)}–{Human.Size(hi.Value)}" : lo.HasValue ? $"≥ {Human.Size(lo.Value)}" : $"≤ {Human.Size(hi!.Value)}";

    public static string DaysName(int d) => d switch { 1 => "day", 7 => "week", 30 => "month", 90 => "3 months", 180 => "6 months", 365 => "year", _ => $"{d} days" };
}

/// <summary>What Tsugi knows about a post beyond the site's own info: whether you downloaded, favourited, queued or already have it.</summary>
public interface IMarks
{
    bool Downloaded(Entry e);
    bool Favourited(Entry e);
    bool InQueue(Entry e);
    bool Owned(Entry e);
    bool Seen(Entry e);
}

public sealed class NoMarks : IMarks
{
    public static readonly NoMarks Instance = new();
    public bool Downloaded(Entry e) => false;
    public bool Favourited(Entry e) => false;
    public bool InQueue(Entry e) => false;
    public bool Owned(Entry e) => false;
    public bool Seen(Entry e) => false;
}
