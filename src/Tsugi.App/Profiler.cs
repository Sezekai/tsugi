using System.IO;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;

namespace Tsugi.App;

/// <summary>
/// Records what the window's thread is doing for a few seconds (the .NET runtime's own sampler, inside Tsugi: nothing to
/// install) and writes which code it was in, so a slow spell names the exact code at fault.
/// </summary>
public static class Profiler
{
    /// <summary>The result: a short summary (for the log) and the full report.</summary>
    public sealed record Result(string Summary, string Report, int Samples);

    private static volatile bool _recording;
    /// <summary>True while a recording runs (the window is slower meanwhile, so slow moments then aren't reported).</summary>
    public static bool Recording => _recording;

    // frames that are only the machinery every piece of window work runs inside
    private static readonly string[] Plumbing =
    {
        "System.Windows.Threading.", "MS.Internal.Threading.", "MS.Win32.HwndWrapper", "MS.Win32.HwndSubclass", "MS.Win32.UnsafeNativeMethods",
        "System.Windows.Application.Run", "System.Windows.Application.RunInternal", "System.Windows.Application.RunDispatcher", "System.Windows.Window.ShowDialog",
        "System.Threading.ExecutionContext.", "System.Threading.Tasks.", "System.Runtime.CompilerServices.", "System.Threading.ThreadPoolWorkQueue",
        "System.Threading.PortableThreadPool", "System.Threading.Thread.StartCallback", "System.Threading.Thread.StartHelper", "Tsugi.App.App.Main",
        "System.Windows.Interop.HwndSource", "System.Windows.Interop.ComponentDispatcher", "MS.Internal.CulturePreservingExecutionContext", "ROOT", "Thread (",
        "Process", "UNMANAGED_CODE_TIME", "?!?", "BROKEN",
    };

    public static async Task<Result> CaptureAsync(TimeSpan length, Func<string, bool> isTargetFrame, CancellationToken ct = default)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tsugi-profile");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"p{Environment.ProcessId}-{DateTime.Now:HHmmss}.nettrace");
        var providers = new List<EventPipeProvider>
        {
            new("Microsoft-DotNETCore-SampleProfiler", EventLevel.Informational),
            new("Microsoft-Windows-DotNETRuntime", EventLevel.Informational, (long)ClrTraceEventParser.Keywords.Default),
        };
        var client = new DiagnosticsClient(Environment.ProcessId);
        _recording = true;
        try
        {
            using var session = client.StartEventPipeSession(providers, requestRundown: true, circularBufferMB: 256);
            var copy = Task.Run(async () => { await using var fs = File.Create(file); await session.EventStream.CopyToAsync(fs); });
            try { await Task.Delay(length, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            session.Stop();
            await copy.ConfigureAwait(false);
        }
        finally { _recording = false; }
        try { return Analyse(file, isTargetFrame, length); }
        finally { try { File.Delete(file); File.Delete(Path.ChangeExtension(file, ".etlx")); } catch { } }
    }

    private static Result Analyse(string file, Func<string, bool> isTargetFrame, TimeSpan length)
    {
        string etlx = TraceLog.CreateFromEventPipeDataFile(file, Path.ChangeExtension(file, ".etlx"));
        using var log = new TraceLog(etlx);
        // every sample's stack, innermost first, per thread
        var byThread = new Dictionary<int, List<string[]>>();
        foreach (var ev in log.Events)
        {
            if (ev.ProviderName != "Microsoft-DotNETCore-SampleProfiler") continue;
            var frames = new List<string>();
            for (var cs = ev.CallStack(); cs is not null && frames.Count < 400; cs = cs.Caller)
            {
                string name = cs.CodeAddress.FullMethodName;
                if (string.IsNullOrEmpty(name)) name = (cs.CodeAddress.ModuleName is { Length: > 0 } m ? m + "!?" : "?!?");
                frames.Add(name);
            }
            if (frames.Count == 0) continue;
            if (!byThread.TryGetValue(ev.ThreadID, out var list)) byThread[ev.ThreadID] = list = new();
            list.Add(frames.ToArray());
        }
        // the window's thread: the one whose samples most often run inside the marker (the window's message loop)
        var target = byThread.OrderByDescending(kv => kv.Value.Count(s => s.Any(isTargetFrame))).FirstOrDefault();
        var samples = target.Value ?? new List<string[]>();
        if (samples.Count == 0) return new Result("Nothing was recorded.", "No samples of the window's thread.", 0);

        bool Plumb(string f) => Plumbing.Any(p => f.StartsWith(p, StringComparison.Ordinal));
        string Short(string f) { int i = f.IndexOf('('); return i > 0 ? f[..i] : f; }
        // each sample without the plumbing
        var clean = samples.Select(s => s.Select(Short).Where(f => !Plumb(f)).ToArray()).ToList();
        int n = clean.Count;
        int idle = clean.Count(s => s.Length == 0);
        var busy = clean.Where(s => s.Length > 0).ToList();

        var inclusive = new Dictionary<string, int>();
        foreach (var s in busy) foreach (var f in s.Distinct()) inclusive[f] = inclusive.GetValueOrDefault(f) + 1;
        var leaf = busy.GroupBy(s => s[0]).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
        var stacks = busy.GroupBy(s => string.Join("\n", s.Take(14))).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ToList();
        string Pct(int c) => $"{100.0 * c / n,5:0.0}%";

        var r = new StringBuilder();
        r.AppendLine($"Window thread recorded for {length.TotalSeconds:0} s: {n:N0} samples, {100.0 * busy.Count / n:0}% busy in code, {100.0 * idle / n:0}% waiting for messages.");
        r.AppendLine();
        r.AppendLine("Where the time went (share of all samples that were inside each method):");
        foreach (var (f, c) in inclusive.OrderByDescending(kv => kv.Value).Take(30).Select(kv => (kv.Key, kv.Value))) r.AppendLine($"  {Pct(c)}  {f}");
        r.AppendLine();
        r.AppendLine("Innermost methods (where the thread actually was):");
        foreach (var (f, c) in leaf.Take(15)) r.AppendLine($"  {Pct(c)}  {f}");
        r.AppendLine();
        r.AppendLine("Most common stacks (innermost first):");
        foreach (var (st, c) in stacks.Take(5)) { r.AppendLine($"  {Pct(c)}"); foreach (var line in st.Split('\n')) r.AppendLine("      " + line); }

        // the summary: the deepest Tsugi method (else the deepest named one) in the hottest stacks
        static bool Ours(string f) => f.StartsWith("Tsugi.", StringComparison.Ordinal);
        var top = inclusive.Where(kv => Ours(kv.Key)).OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{Short(kv.Key)} {100.0 * kv.Value / n:0}%").ToList();
        var topAny = leaf.Take(3).Select(x => $"{x.Key} {100.0 * x.Item2 / n:0}%");
        string summary = $"{100.0 * busy.Count / n:0}% busy. Tsugi code: {(top.Count > 0 ? string.Join(", ", top) : "none")}. Innermost: {string.Join(", ", topAny)}.";
        return new Result(summary, r.ToString(), n);
    }
}
