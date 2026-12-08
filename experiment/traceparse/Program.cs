using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;

// For each stall the probe saw, what the UI thread's sampled stacks were doing.
var path = args[0];
var minStall = args.Length > 1 ? double.Parse(args[1]) : 40;
var etlx = TraceLog.CreateFromEventPipeDataFile(path, null, new TraceLogOptions { ContinueOnError = true });
using var log = new TraceLog(etlx);
var marks = new List<(double T, string What, int Tid)>();
var stalls = new List<(double End, double Ms)>();
var samples = new List<(double T, int Tid, List<string> Frames)>();
foreach (var ev in log.Events)
{
    if (ev.ProviderName == "Inu-StallExperiment")
    {
        if (ev.EventName.Contains("Mark")) marks.Add((ev.TimeStampRelativeMSec, (string)ev.PayloadValue(0), ev.ThreadID));
        else stalls.Add((ev.TimeStampRelativeMSec, double.Parse((string)ev.PayloadValue(0), System.Globalization.CultureInfo.InvariantCulture)));
    }
    else if (ev.ProviderName == "Microsoft-DotNETCore-SampleProfiler")
    {
        var frames = new List<string>();
        for (var s = ev.CallStack(); s != null; s = s.Caller)
        {
            var name = s.CodeAddress.FullMethodName;
            if (string.IsNullOrEmpty(name)) name = s.CodeAddress.ModuleName + "!?";
            frames.Add(name);
        }
        samples.Add((ev.TimeStampRelativeMSec, ev.ThreadID, frames));
    }
}
if (Environment.GetEnvironmentVariable("DUMP") is { } d) { foreach (var f in samples.Where(s => s.Frames.Any(x => x.Contains(d))).Take(1).SelectMany(s => s.Frames)) Console.WriteLine(f); }
if (Environment.GetEnvironmentVariable("NAMES") is not null) { foreach (var g in log.Events.Where(e => e.ProviderName == "Inu-StallExperiment").GroupBy(e => e.EventName)) Console.WriteLine($"{g.Key}: {g.Count()}"); }
if (marks.Count == 0) { Console.WriteLine("no marks"); return; }
var ui = (marks.FirstOrDefault(m => m.What == "present again" || m.What == "send").Tid is var u and > 0) ? u : marks[0].Tid;
var t0 = marks.FirstOrDefault(m => m.What == "new window").T;
Console.WriteLine($"ui thread {ui}, {samples.Count(s => s.Tid == ui)} ui samples, {marks.Count} marks, {stalls.Count} stalls");
foreach (var st in stalls.Where(s => s.Ms >= minStall))
{
    var start = st.End - st.Ms;
    var before = marks.Where(m => m.T <= start + 1).Select(m => m.What).LastOrDefault();
    var inWin = samples.Where(s => s.Tid == ui && s.T >= start && s.T <= st.End).ToList();
    Console.WriteLine($"\n=== stall {st.Ms:0} ms at {start - t0:0} (after '{before}'), {inWin.Count} ui samples");
    var incl = new Dictionary<string, int>();
    foreach (var s in inWin)
        foreach (var f in s.Frames.Distinct()) incl[f] = incl.GetValueOrDefault(f) + 1;
    foreach (var kv in incl.Where(kv => kv.Value * 1.0 / Math.Max(1, inWin.Count) >= 0.15)
                 .Where(kv => !kv.Key.StartsWith("System.Threading.") && !kv.Key.Contains("ExecutionContext"))
                 .OrderByDescending(kv => kv.Value).Take(int.Parse(Environment.GetEnvironmentVariable("TOP") ?? "45")))
        Console.WriteLine($"  {kv.Value,4} {Trunc(kv.Key)}");
    var leaf = inWin.GroupBy(s => Trunc(s.Frames.FirstOrDefault() ?? "?")).OrderByDescending(g => g.Count()).Take(6);
    Console.WriteLine("  leaves: " + string.Join(" | ", leaf.Select(g => $"{g.Count()} {g.Key}")));
}
static string Trunc(string s) => s.Length > 160 ? s[..160] : s;
