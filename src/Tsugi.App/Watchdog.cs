using System.Diagnostics;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Threading;
using Tsugi.Data;

namespace Tsugi.App;

/// <summary>
/// Notes anything that makes the window wait: each piece of work on the window's thread that takes longer than
/// <see cref="LimitMs"/> goes in the log (L) as "Slow: … took N ms", naming the code that ran, so slowness on a particular
/// PC can be traced. Also says at start whether Windows lets the app draw with the graphics card.
/// </summary>
public static class Watchdog
{
    public const double LimitMs = 120;
    private static readonly Stack<(DispatcherOperation op, long start)> _running = new();
    private static readonly FieldInfo? MethodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Dictionary<string, (int count, double worst)> _seen = new();
    public static int SlowCount { get; private set; }

    public static void Start(Dispatcher d)
    {
        int tier = RenderCapability.Tier >> 16;
        AppLog.Info(tier switch
        {
            2 => "Drawing with the graphics card (full support).",
            1 => "Drawing with the graphics card (partial support).",
            _ => "Windows has Tsugi drawing without the graphics card, which is slow. Updating the graphics driver usually fixes this.",
        });
        d.Hooks.OperationStarted += (_, e) => _running.Push((e.Operation, Stopwatch.GetTimestamp()));
        d.Hooks.OperationCompleted += (_, e) => Done(e.Operation);
        d.Hooks.OperationAborted += (_, e) => Done(e.Operation);
    }

    private static void Done(DispatcherOperation op)
    {
        while (_running.Count > 0)
        {
            var (o, start) = _running.Pop();
            if (o != op) continue;
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (ms > LimitMs) Report(op, ms);
            return;
        }
    }

    private static void Report(DispatcherOperation op, double ms)
    {
        string what = "window work";
        try
        {
            if (MethodField?.GetValue(op) is Delegate del)
                what = (del.Method.DeclaringType?.Name is { } t ? t.Split('+')[0].Split('<')[0] + "." : "") + del.Method.Name.Replace("<", "").Split('>')[0];
        }
        catch { }
        SlowCount++;
        var (n, worst) = _seen.TryGetValue(what, out var s) ? s : (0, 0);
        _seen[what] = (n + 1, Math.Max(worst, ms));
        // the first few of each kind in full, then only new worsts, so a repeating slow spot doesn't flood the log
        if (n < 3 || ms > worst * 1.5) AppLog.Warn($"Slow: {what} took {ms:0} ms ({op.Priority}).");
    }

    public static string Summary() => _seen.Count == 0 ? "Nothing slow so far."
        : string.Join("\n", _seen.OrderByDescending(kv => kv.Value.worst).Take(12).Select(kv => $"{kv.Key}: {kv.Value.count}× (worst {kv.Value.worst:0} ms)"));
}
