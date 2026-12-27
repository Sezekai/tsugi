using System.Security.Cryptography;
using Tsugi.Core;

namespace Tsugi.Data;

/// <summary>
/// Finds the pictures and videos you already have, so posts you own are marked (and skipped when queued). Names are read first:
/// Danbooru and Gelbooru names carry the MD5, Zerochan and yande.re names the post number, so most files need no reading at all.
/// Other files have their MD5 worked out, which reads the whole file. Only new or changed files are read on later scans.
/// Can be paused and resumed; progress is saved as it goes.
/// </summary>
public sealed class OwnedScan
{
    public static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".avif", ".jfif", ".mp4", ".webm", ".mkv", ".mov", ".m4v", ".zip" };

    private readonly Db _db;
    private CancellationTokenSource? _cts;
    public JobProgress? Progress { get; private set; }
    public bool Running { get; private set; }
    /// <summary>Files bigger than this aren't read for an MD5 (very large videos are rarely booru posts).</summary>
    public long MaxHashBytes { get; set; } = 400L << 20;
    public event Action<string>? Finished;

    public OwnedScan(Db db) { _db = db; }

    public void Stop() => _cts?.Cancel();

    public void Start(IReadOnlyList<string>? dirs = null)
    {
        if (Running) return;
        Running = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var list = dirs ?? _db.OwnedDirs();
        Progress = new JobProgress("Looking for pictures you already have", 0) { Current = "Listing files…" };
        _ = Task.Run(() =>
        {
            int named = 0, hashed = 0, removed = 0, missing = 0;
            try
            {
                foreach (var dir in list)
                {
                    if (!Directory.Exists(dir)) { missing++; AppLog.Warn($"{dir} can't be reached (is its drive connected?); it's skipped this time and its files stay known."); continue; }
                    var known = _db.OwnedFilesUnder(dir);
                    var files = new List<FileInfo>();
                    foreach (var path in SafeFiles(dir, ct)) { try { files.Add(new FileInfo(path)); } catch { } if (files.Count % 2000 == 0) Progress.Current = $"Listing files… {files.Count:N0} so far"; }
                    var todo = files.Where(f => !known.TryGetValue(f.FullName, out var k) || k.size != f.Length || k.mtime != f.LastWriteTimeUtc.Ticks).ToList();
                    var present = files.Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var gone = known.Keys.Where(k => !present.Contains(k)).ToList();
                    if (gone.Count > 0) { _db.RemoveOwned(gone); removed += gone.Count; }
                    Progress.Total += todo.Count;
                    var batch = new List<(string, long, long, string, Site?, long)>();
                    var lastSave = DateTime.UtcNow;
                    foreach (var f in todo)
                    {
                        ct.ThrowIfCancellationRequested();
                        Progress.Current = f.Name;
                        string md5 = FileNames.Md5FromName(f.Name) ?? "";
                        var post = FileNames.PostFromName(f.Name);
                        if (md5.Length == 0 && post is null && f.Length <= MaxHashBytes)
                        {
                            try { md5 = HashFile(f.FullName, ct); hashed++; } catch (IOException) { }
                        }
                        else named++;
                        batch.Add((f.FullName, f.Length, f.LastWriteTimeUtc.Ticks, md5, post?.site, post?.id ?? 0));
                        Progress.Step();
                        if (batch.Count >= 500 || DateTime.UtcNow - lastSave > TimeSpan.FromSeconds(30)) { _db.SaveOwned(batch); batch.Clear(); lastSave = DateTime.UtcNow; }
                    }
                    _db.SaveOwned(batch);
                }
                Progress.Finish();
                string s = $"Finished: {named + hashed:N0} new or changed files ({named:N0} known by name, {hashed:N0} read), {removed:N0} no longer there" + (missing > 0 ? $", {missing} folder(s) unreachable" : "") + $" · took {Human.Clock(Progress.Elapsed)}";
                AppLog.Info(s);
                Finished?.Invoke(s);
            }
            catch (OperationCanceledException)
            {
                Progress.Finish();
                Finished?.Invoke("Stopped. What was found so far is kept, and the next scan carries on from there.");
            }
            catch (Exception e) { AppLog.Error("Looking for pictures you already have failed: " + e.Message); Finished?.Invoke("Failed: " + e.Message); }
            finally { Running = false; }
        });
    }

    private static IEnumerable<string> SafeFiles(string dir, CancellationToken ct)
    {
        var stack = new Stack<string>(); stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string d = stack.Pop();
            string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
            try { files = Directory.GetFiles(d); subs = Directory.GetDirectories(d); } catch { }
            foreach (var f in files) if (Exts.Contains(Path.GetExtension(f))) yield return f;
            foreach (var s in subs) stack.Push(s);
        }
    }

    private static string HashFile(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        using var md5 = MD5.Create();
        var buf = new byte[1 << 20];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); md5.TransformBlock(buf, 0, n, null, 0); }
        md5.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(md5.Hash!).ToLowerInvariant();
    }
}
