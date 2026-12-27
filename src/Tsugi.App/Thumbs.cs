using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tsugi.Core;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// Thumbnails ready to draw, held in memory up to a budget (least recently drawn go first). The grid asks for what it's drawing;
/// anything missing is fetched (PreviewCache) and decoded on background threads, newest requests first, and the grid redraws as
/// they arrive. Also loads full-size pictures for the viewer and hover card.
/// </summary>
public sealed class Thumbs
{
    private sealed class Item { public BitmapSource Bmp = null!; public long Bytes; public LinkedListNode<string> Node = null!; }

    private readonly PreviewCache _cache;
    private readonly Dispatcher _ui;
    private readonly Dictionary<string, Item> _have = new();
    private readonly LinkedList<string> _lru = new();
    private readonly HashSet<string> _loading = new();
    private readonly HashSet<string> _failed = new();
    private readonly object _qLock = new();
    private readonly List<Post> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private HashSet<string> _wanted = new();
    private long _bytes;
    private bool _posted;

    public long BudgetBytes { get; set; } = 500L << 20;
    public event Action? Arrived;

    public Thumbs(PreviewCache cache, Dispatcher ui, int threads = 6)
    {
        _cache = cache; _ui = ui;
        for (int i = 0; i < threads; i++) new Thread(Run) { IsBackground = true, Name = "Tsugi thumbnails " + i }.Start();
    }

    public bool Failed(Post p) => _failed.Contains(p.Key);

    /// <summary>The thumbnail if it's in memory; otherwise asks for it and returns null.</summary>
    public BitmapSource? Get(Post p)
    {
        if (_have.TryGetValue(p.Key, out var it)) { _lru.Remove(it.Node); _lru.AddLast(it.Node); return it.Bmp; }
        if (!_loading.Contains(p.Key) && !_failed.Contains(p.Key))
        {
            _loading.Add(p.Key);
            lock (_qLock) _queue.Add(p);
            _signal.Release();
        }
        return null;
    }

    public void SetWanted(HashSet<string> keys) => Volatile.Write(ref _wanted, keys);

    private void Run()
    {
        while (true)
        {
            _signal.Wait();
            Post? p;
            lock (_qLock)
            {
                if (_queue.Count == 0) continue;
                p = _queue[^1]; _queue.RemoveAt(_queue.Count - 1);
            }
            if (!Volatile.Read(ref _wanted).Contains(p.Key)) { string k0 = p.Key; _ui.BeginInvoke(() => _loading.Remove(k0)); continue; }
            BitmapSource? bmp = null;
            try
            {
                string? file = _cache.GetAsync(p, CancellationToken.None).GetAwaiter().GetResult();
                if (file is not null) bmp = Decode(file, 480);
            }
            catch { bmp = null; }
            var got = bmp; string key = p.Key;
            _ui.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _loading.Remove(key);
                if (got is null) { _failed.Add(key); Changed(); return; }
                if (_have.ContainsKey(key)) return;
                var it = new Item { Bmp = got, Bytes = (long)got.PixelWidth * got.PixelHeight * 4 };
                it.Node = _lru.AddLast(key);
                _have[key] = it; _bytes += it.Bytes;
                while (_bytes > BudgetBytes && _lru.First is { } old)
                {
                    _lru.RemoveFirst();
                    if (_have.Remove(old.Value, out var ex)) _bytes -= ex.Bytes;
                }
                Changed();
            });
        }
    }

    private void Changed()
    {
        if (_posted) return;
        _posted = true;
        _ui.BeginInvoke(DispatcherPriority.Render, () => { _posted = false; Arrived?.Invoke(); });
    }

    /// <summary>Decodes a picture file, at most <paramref name="maxWidth"/> wide (0: full size). Frozen, so any thread can draw it.</summary>
    public static BitmapSource? Decode(string file, int maxWidth)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (maxWidth > 0) bi.DecodePixelWidth = maxWidth;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            if (maxWidth > 0 && bi.PixelWidth < maxWidth) return bi;
            return bi;
        }
        catch { return null; }
    }

    public void Clear() { _have.Clear(); _lru.Clear(); _bytes = 0; _failed.Clear(); }
}
