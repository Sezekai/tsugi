using System.IO.Compression;
using System.Text.Json;
using Tsugi.Core;
using Tsugi.Data.Boorus;

namespace Tsugi.Data;

/// <summary>Everything in one backup file (a .zip holding tsugi-backup.json).</summary>
public sealed class BackupData
{
    public int Version { get; set; } = 1;
    public DateTime Made { get; set; } = DateTime.UtcNow;
    public string App { get; set; } = "";
    public List<SavedSearch> SavedTags { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<BackupQueue> Queues { get; set; } = new();
    public List<string> OwnedFolders { get; set; } = new();
    public List<BackupDownload> Downloads { get; set; } = new();
    /// <summary>What's on your site accounts: favourites (post info, so nothing is lost with the account) and saved searches.</summary>
    public List<BackupAccount> Accounts { get; set; } = new();
}

public sealed class BackupQueue { public string Name { get; set; } = ""; public string Folder { get; set; } = ""; public bool Pinned { get; set; } public List<Post> Items { get; set; } = new(); }
public sealed class BackupDownload { public string Key { get; set; } = ""; public string Md5 { get; set; } = ""; public string Path { get; set; } = ""; }
public sealed class BackupAccount
{
    public Site Site { get; set; }
    public string User { get; set; } = "";
    public DateTime? Read { get; set; }
    public string? Problem { get; set; }
    public List<Post> Favourites { get; set; } = new();
    public List<RemoteSearch> SavedSearches { get; set; } = new();
}

/// <summary>
/// Backups: Tsugi's own data (saved tags, categories, queues, download history) plus what lives on your accounts (every favourite
/// with its post info, and saved searches), so losing an account loses nothing. Kept in Backups beside the program, last 10.
/// </summary>
public sealed class Backups
{
    private readonly Db _db;
    private readonly SiteClients _sites;
    private readonly AccountStore _accounts;
    public string Folder { get; set; }
    public int Keep { get; set; } = 10;
    public JobProgress? Progress { get; private set; }

    public Backups(Db db, SiteClients sites, AccountStore accounts, string folder) { _db = db; _sites = sites; _accounts = accounts; Folder = folder; }

    public List<FileInfo> List() => Directory.Exists(Folder) ? new DirectoryInfo(Folder).GetFiles("Tsugi backup *.zip").OrderByDescending(f => f.LastWriteTimeUtc).ToList() : new();

    /// <summary>Makes a backup. <paramref name="withAccounts"/>: also read favourites from each signed-in site (slow, polite).</summary>
    public async Task<string> MakeAsync(bool withAccounts, string appVersion, CancellationToken ct)
    {
        Progress = new JobProgress("Backing up", 0) { Current = "Tsugi's own data" };
        var data = new BackupData { App = appVersion, SavedTags = _db.Searches(), Categories = _db.Categories(), OwnedFolders = _db.OwnedDirs() };
        foreach (var q in _db.Queues())
            data.Queues.Add(new BackupQueue { Name = q.Name, Folder = q.Folder, Pinned = q.Pinned, Items = _db.QueueItems(q.Id).Where(i => i.State != ItemState.Done).Select(i => i.Post).ToList() });
        // previous account data carries forward, so a site that's down today doesn't empty your favourites in the backup
        var previous = LatestAccounts();
        if (withAccounts)
        {
            foreach (var site in Sites.All)
            {
                var acc = _accounts[site];
                if (!acc.SignedIn) { if (previous.FirstOrDefault(p => p.Site == site) is { } old) data.Accounts.Add(old); continue; }
                var ba = new BackupAccount { Site = site, User = acc.User };
                try
                {
                    var client = _sites[site];
                    if (client.FavouritesQuery is { } fq)
                    {
                        string? cursor = null;
                        do
                        {
                            Progress.Current = $"{Sites.Name(site)} favourites · {ba.Favourites.Count:N0} so far";
                            var page = await client.SearchAsync(fq, cursor, ct).ConfigureAwait(false);
                            ba.Favourites.AddRange(page.Posts);
                            Progress.Step(page.Posts.Count);
                            cursor = page.Next;
                        } while (cursor is not null);
                        _db.AddFavs(ba.Favourites);
                    }
                    try { ba.SavedSearches = await client.SavedSearchesAsync(ct).ConfigureAwait(false); } catch (SiteException) { }
                    ba.Read = DateTime.UtcNow;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    ba.Problem = e.Message;
                    if (previous.FirstOrDefault(p => p.Site == site) is { } old) { ba.Favourites = old.Favourites; ba.SavedSearches = old.SavedSearches; ba.Read = old.Read; }
                }
                data.Accounts.Add(ba);
            }
        }
        else data.Accounts = previous;

        Directory.CreateDirectory(Folder);
        string path = FileNames.Free(Folder, $"Tsugi backup {DateTime.Now:yyyy-MM-dd HH.mm}.zip");
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("tsugi-backup.json", CompressionLevel.Optimal);
            using var w = entry.Open();
            await JsonSerializer.SerializeAsync(w, data, new JsonSerializerOptions(Db.Json) { WriteIndented = true }, ct).ConfigureAwait(false);
        }
        File.Move(tmp, path);
        // keep the newest few (Tsugi's own files, so a normal delete)
        foreach (var old in List().Skip(Keep)) { try { old.Delete(); } catch { } }
        Progress.Finish();
        AppLog.Info($"Backup made: {path} ({data.SavedTags.Count} saved tags, {data.Accounts.Sum(a => a.Favourites.Count):N0} favourites).");
        return path;
    }

    public static BackupData Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var e = zip.GetEntry("tsugi-backup.json") ?? throw new InvalidDataException("This isn't a Tsugi backup.");
        using var s = e.Open();
        return JsonSerializer.Deserialize<BackupData>(s, Db.Json) ?? throw new InvalidDataException("The backup is empty.");
    }

    private List<BackupAccount> LatestAccounts()
    {
        foreach (var f in List())
        {
            try { return Read(f.FullName).Accounts; } catch { }
        }
        return new();
    }

    /// <summary>Brings a backup's saved tags, categories and queues back. Ones with the same name aren't doubled up.</summary>
    public string Restore(BackupData data)
    {
        var catMap = new Dictionary<long, long>();
        var cats = _db.Categories();
        foreach (var c in data.Categories)
        {
            var have = cats.FirstOrDefault(x => x.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase));
            long oldId = c.Id;
            if (have is not null) { catMap[oldId] = have.Id; continue; }
            c.Id = 0; catMap[oldId] = _db.SaveCategory(c);
        }
        var names = _db.Searches().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int tags = 0, queues = 0;
        foreach (var s in data.SavedTags)
        {
            if (names.Contains(s.Name)) continue;
            s.Id = 0;
            s.Categories = s.Categories.Where(catMap.ContainsKey).Select(x => catMap[x]).ToHashSet();
            _db.SaveSearch(s); tags++;
        }
        var qnames = _db.Queues().Select(q => q.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var q in data.Queues)
        {
            if (qnames.Contains(q.Name)) continue;
            long id = _db.AddQueue(q.Name, q.Folder);
            _db.UpdateQueue(id, q.Name, q.Folder, q.Pinned);
            _db.AddToQueue(id, q.Items); queues++;
        }
        foreach (var d in data.OwnedFolders) _db.AddOwnedDir(d);
        foreach (var a in data.Accounts) _db.AddFavs(a.Favourites);
        return $"Restored {tags} saved tags, {queues} queues and {data.Accounts.Sum(a => a.Favourites.Count):N0} favourites' info.";
    }
}
