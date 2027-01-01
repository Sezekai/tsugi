using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// Notes anything that makes the window wait: each piece of work on the window's thread that takes longer than
/// <see cref="LimitMs"/> goes in the log (L) as "Slow: … took N ms", naming the code that ran, how much of it was the .NET
/// garbage collector, and (for drawing) which elements kept changing size. A slow spell that goes on (several long waits
/// close together) is recorded for a few seconds with the runtime's sampler, and logs\profile-*.txt says exactly which code
/// the window's thread was in. Also says at start whether Windows lets the app draw with the graphics card.
/// </summary>
public static class Watchdog
{
    public const double LimitMs = 120;
    private static readonly Stack<(DispatcherOperation op, long start, TimeSpan gc, int gcs)> _running = new();
    private static readonly FieldInfo? MethodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? ArgsField = typeof(DispatcherOperation).GetField("_args", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? TickField = typeof(DispatcherTimer).GetField("Tick", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Dictionary<string, (int count, double worst)> _seen = new();
    public static int SlowCount { get; private set; }
    /// <summary>A line about what the window shows (screen, view, how many tiles and rows), added to slow drawing reports.</summary>
    public static Func<string>? Context;

    // elements changing size during the current piece of work (an element that keeps resizing makes layout go round and round)
    private static int _resizes;
    private static readonly Dictionary<string, int> _resizedBy = new();

    // the log gets at most this many "Slow:" lines a minute (a slow spell used to add one per frame, and the log drawer
    // showing them then made the next frame slow too)
    private const int LinesPerMinute = 12;
    private static long _minute;
    private static int _linesThisMinute, _held;

    public static void Start(Dispatcher d)
    {
        int tier = RenderCapability.Tier >> 16;
        AppLog.Info(tier switch
        {
            2 => "Drawing with the graphics card (full support).",
            1 => "Drawing with the graphics card (partial support).",
            _ => "Windows has Tsugi drawing without the graphics card, which is slow. Updating the graphics driver usually fixes this.",
        });
        d.Hooks.OperationStarted += (_, e) =>
        {
            if (_running.Count == 0 && _resizes > 0) { _resizes = 0; _resizedBy.Clear(); }
            _running.Push((e.Operation, Stopwatch.GetTimestamp(), GC.GetTotalPauseDuration(), GC.CollectionCount(2)));
        };
        d.Hooks.OperationCompleted += (_, e) => Done(e.Operation);
        d.Hooks.OperationAborted += (_, e) => Done(e.Operation);
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnResized), true);
    }

    private static void OnResized(object sender, SizeChangedEventArgs e)
    {
        if (_running.Count == 0 || e.OriginalSource != sender) return;
        _resizes++;
        if (_resizedBy.Count < 400 && sender is FrameworkElement fe)
        {
            string key = fe.GetType().Name + (fe.Name.Length > 0 ? " " + fe.Name : "");
            _resizedBy[key] = _resizedBy.GetValueOrDefault(key) + 1;
        }
    }

    private static void Done(DispatcherOperation op)
    {
        while (_running.Count > 0)
        {
            var (o, start, gc, gcs) = _running.Pop();
            if (o != op) continue;
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (ms > LimitMs) Report(op, ms, (GC.GetTotalPauseDuration() - gc).TotalMilliseconds, GC.CollectionCount(2) - gcs);
            return;
        }
    }

    /// <summary>The code a piece of window work runs: Tsugi's method (for a lambda, the method it's written in), a timer's
    /// Tick handlers, or the async method an await resumed.</summary>
    public static string Name(DispatcherOperation op)
    {
        string what = "window work";
        try
        {
            if (MethodField?.GetValue(op) is not Delegate del) return what;
            var t = del.Method.DeclaringType;
            string type = (t?.FullName ?? "?").Replace("+<>c__DisplayClass", "+").Replace("+<>c", "");
            string m = del.Method.Name;
            var inner = System.Text.RegularExpressions.Regex.Match(m, @"^<([^>]*)>");
            what = type + "." + (inner.Success ? inner.Groups[1].Value + " (lambda)" : m);
            if (del.Target is DispatcherTimer timer && TickField?.GetValue(timer) is Delegate tick)
                what = "timer: " + string.Join(", ", tick.GetInvocationList().Select(h =>
                {
                    var hm = System.Text.RegularExpressions.Regex.Match(h.Method.Name, @"^<([^>]*)>");
                    return (h.Method.DeclaringType?.Name ?? "?").Split('+')[0] + "." + (hm.Success ? hm.Groups[1].Value : h.Method.Name);
                }));
            if (type.Contains("AwaitTaskContinuation") || type.Contains("SynchronizationContext"))
            {
                object? arg = ArgsField?.GetValue(op);
                string? found = null;
                for (int depth = 0; depth < 3 && arg is not null && found is null; depth++)
                {
                    string tn = arg is Delegate d2 ? (d2.Target?.GetType().FullName ?? d2.Method.DeclaringType?.FullName ?? "") : arg.GetType().FullName ?? "";
                    var am = System.Text.RegularExpressions.Regex.Match(tn, @"([\w.]+)\+<(\w+)>d__");
                    if (am.Success) found = am.Groups[1].Value.Split('.').Last() + "." + am.Groups[2].Value + " (after an await)";
                    arg = arg is Delegate d3 ? d3.Target : null;
                }
                if (found is not null) what = found;
            }
        }
        catch { }
        return what;
    }

    private static void Report(DispatcherOperation op, double ms, double gcMs, int gen2)
    {
        if (Profiler.Recording) return;   // the sampler slows everything while it runs
        string what = Name(op);
        var extra = new List<string>();
        if (gcMs >= Math.Max(30, ms * 0.2)) extra.Add($"the garbage collector paused it {gcMs:0} ms{(gen2 > 0 ? $" ({gen2} full)" : "")}");
        if (_resizes >= 100)
            extra.Add($"{_resizes:N0} size changes (most: {string.Join(", ", _resizedBy.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} ×{kv.Value:N0}"))})");
        bool drawing = op.Priority is DispatcherPriority.Render or DispatcherPriority.Loaded || what.StartsWith("System.Windows");
        if (Context is not null && drawing) try { extra.Add(Context()); } catch { }

        SlowCount++;
        var (n, worst) = _seen.TryGetValue(what, out var s) ? s : (0, 0);
        _seen[what] = (n + 1, Math.Max(worst, ms));
        Spell(ms, what);
        // the first few of each kind, then only new worsts, and never more than a dozen lines a minute
        if (!(n < 3 || ms > worst * 1.5)) return;
        long minute = Environment.TickCount64 / 60000;
        if (minute != _minute)
        {
            if (_held > 0) AppLog.Warn($"Slow: {_held:N0} more slow moments weren't listed (the summary when Tsugi closes counts them all).");
            _minute = minute; _linesThisMinute = 0; _held = 0;
        }
        if (++_linesThisMinute > LinesPerMinute) { _held++; return; }
        AppLog.Warn($"Slow: {what} took {ms:0} ms ({op.Priority}){(extra.Count > 0 ? " · " + string.Join(" · ", extra) : "")}.");
    }

    // ---- recording a slow spell ----

    private static readonly Queue<(long at, double ms, string what)> _recent = new();
    private static long _lastRecording = long.MinValue;
    private static int _recordings;
    public static int MaxRecordings { get; set; } = 3;

    /// <summary>Three waits of 300 ms or more within 20 seconds: record the next 8 seconds (at most every 10 minutes, 3 a run).</summary>
    private static void Spell(double ms, string what)
    {
        if (ms < 300) return;
        long now = Environment.TickCount64;
        _recent.Enqueue((now, ms, what));
        while (_recent.Count > 0 && now - _recent.Peek().at > 20000) _recent.Dequeue();
        if (_recent.Count < 3 || _recordings >= MaxRecordings || now - _lastRecording < 600000 || Profiler.Recording) return;
        var why = _recent.ToList();
        _recent.Clear();
        Record(TimeSpan.FromSeconds(8), "a slow spell: " + string.Join("; ", why.Select(w => $"{w.what.Split(" · ")[0]} {w.ms:0} ms")));
    }

    /// <summary>Records the window's thread for a while and writes logs\profile-&lt;time&gt;.txt; the log gets the gist.</summary>
    public static Task<Profiler.Result?> Record(TimeSpan length, string why)
    {
        _lastRecording = Environment.TickCount64;
        _recordings++;
        string context = "";
        try { context = Context?.Invoke() ?? ""; } catch { }
        AppLog.Info($"Recording what the window is doing for {length.TotalSeconds:0} s, after {why}.");
        return Task.Run(async () =>
        {
            try
            {
                var r = await Profiler.CaptureAsync(length, f => f.StartsWith("System.Windows.Threading.Dispatcher.PushFrame", StringComparison.Ordinal) || f.StartsWith("System.Windows.Threading.Dispatcher.Run", StringComparison.Ordinal)).ConfigureAwait(false);
                string name = $"profile-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt";
                try
                {
                    Directory.CreateDirectory(AppPaths.Logs);
                    File.WriteAllText(Path.Combine(AppPaths.Logs, name), $"Tsugi {App.Version} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}\nRecorded after {why}\nWindow: {context}\n\n{r.Report}");
                    foreach (var old in new DirectoryInfo(AppPaths.Logs).GetFiles("profile-*.txt").OrderByDescending(f => f.Name).Skip(10)) try { old.Delete(); } catch { }
                }
                catch { }
                AppLog.Warn($"Slow spell recorded ({r.Samples:N0} samples): {r.Summary} Details: logs\\{name}");
                return r;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Couldn't record the slow spell: " + ex.Message);
                return null;
            }
        });
    }

    public static string Summary() => _seen.Count == 0 ? "Nothing slow so far."
        : string.Join("\n", _seen.OrderByDescending(kv => kv.Value.worst).Take(12).Select(kv => $"{kv.Key}: {kv.Value.count}× (worst {kv.Value.worst:0} ms)"));
}
