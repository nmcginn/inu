using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Inu.Footprint;
using Inu.Testing;

// inu-footprint --package <dir> --rid <rid> --out <dir> [--baseline <file>] [--record <file>] [--runs N] [--launches N] [--gate-times false] [--report-only <metric,...>]
//
// Measures the packaged binaries in <dir> (scripts/package.sh's layout) against PLAN §4.9 and, given
// a baseline, fails with exit 1 on a regression of more than 15% (decision 16). --gate-times false
// still compares the timings but doesn't fail on them, for runners whose speed swings between runs
// (CI's macOS machines, decision 73); --report-only does the same for the metrics it names (on
// Windows, the CLI send that saves, which mostly measures the runner's disk, decision 79). Writes
// footprint.json and footprint.md to --out, and appends the table to $GITHUB_STEP_SUMMARY when CI
// sets it. --record writes this run's numbers as a new baseline. Exit 2 when it can't measure.
var options = ParseArguments(args);
if (options is null)
{
    Console.Error.WriteLine("usage: --package <dir> --rid <rid> --out <dir> [--baseline <file>] [--record <file>] [--runs N] [--launches N] [--gate-times false] [--report-only <metric,...>]");
    return 2;
}

var (cli, app, install) = Layout(options.Package, options.Rid);
foreach (var path in new[] { cli, app })
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"footprint: no {path}. Run `make package RID={options.Rid}` first.");
        return 2;
    }
}

var home = Path.Combine(Path.GetTempPath(), "inu-footprint-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(home);
var report = new FootprintReport
{
    Rid = options.Rid,
    Machine = $"{RuntimeInformation.OSDescription}, {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} logical CPUs",
    MeasuredAt = DateTimeOffset.UtcNow,
    Metrics = [],
};

try
{
    await using var server = await LoopbackServer.StartAsync();
    var small = "{\"id\":1,\"name\":\"shiba\",\"good\":true}"u8.ToArray();
    server.RouteBytes("/small", small, ("Content-Type", "application/json"));
    server.RouteBytes("/20mb", TwentyMbJson(), ("Content-Type", "application/json"));

    Console.WriteLine($"footprint: CLI, {options.Runs} sends each way ({cli})");
    await new CliMeasurer(cli, home, options.Runs).MeasureAsync(server.Url("/small"), small, report, CancellationToken.None);
    Console.WriteLine($"footprint: GUI, {options.Launches} launches and a 20 MB response ({app})");
    await new AppMeasurer(app, home, options.Launches).MeasureAsync(server.Url("/20mb"), report, CancellationToken.None);
    report.Metrics["app.installBytes"] = Runner.DirectoryBytes(install);
}
catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine($"footprint: couldn't measure: {e.Message}");
    return 2;
}
finally
{
    try
    {
        Directory.Delete(home, recursive: true);
    }
    catch (IOException)
    {
        // A process that outlived its kill can hold a file for a moment; the temp folder is the OS's to clear.
    }
}

var baseline = options.Baseline is { } baselinePath && File.Exists(baselinePath)
    ? JsonSerializer.Deserialize(File.ReadAllText(baselinePath), FootprintJson.Default.FootprintReport)
    : null;
var (markdown, regressions) = Render(report, baseline, options.Baseline, options.GateTimes, options.ReportOnly);

Directory.CreateDirectory(options.Out);
File.WriteAllText(Path.Combine(options.Out, "footprint.json"), JsonSerializer.Serialize(report, FootprintJson.Default.FootprintReport) + "\n");
File.WriteAllText(Path.Combine(options.Out, "footprint.md"), markdown);
if (options.Record is { } record)
{
    File.WriteAllText(record, JsonSerializer.Serialize(report, FootprintJson.Default.FootprintReport) + "\n");
}

if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
{
    File.AppendAllText(summary, markdown);
}

Console.WriteLine(markdown);
// The JSON too, so a run's exact numbers can be read from its log and committed as a baseline.
Console.WriteLine(JsonSerializer.Serialize(report, FootprintJson.Default.FootprintReport));
if (regressions.Count > 0)
{
    Console.Error.WriteLine($"footprint: {regressions.Count} regression(s) of more than {MetricCatalogue.RegressionTolerance * 100:0}% against {options.Baseline}: {string.Join(", ", regressions)}.");
    return 1;
}

return 0;

static (string Cli, string App, string Install) Layout(string package, string rid)
{
    var exe = rid.StartsWith("win-", StringComparison.Ordinal) ? ".exe" : "";
    // Decision 26 and 72: INU at the install root and `inu` in bin/ beside it; on macOS, inside the bundle.
    var root = rid.StartsWith("osx-", StringComparison.Ordinal) ? Path.Join(package, "INU.app", "Contents", "MacOS") : Path.Join(package, "INU");
    var install = rid.StartsWith("osx-", StringComparison.Ordinal) ? Path.Join(package, "INU.app") : root;
    return (Path.Join(root, "bin", "inu" + exe), Path.Join(root, "INU" + exe), install);
}

static (string Markdown, List<string> Regressions) Render(FootprintReport report, FootprintReport? baseline, string? baselinePath, bool gateTimes, IReadOnlySet<string> reportOnly)
{
    var regressions = new List<string>();
    var md = new StringBuilder();
    md.Append(CultureInfo.InvariantCulture, $"## Footprint: {report.Rid}\n\n");
    md.Append(CultureInfo.InvariantCulture, $"{report.Machine}. Budgets are PLAN §4.9's, set for a mid-range laptop, so a CI runner's numbers are a guide; a regression is more than {MetricCatalogue.RegressionTolerance * 100:0}% and more than the metric's noise floor over the baseline");
    md.Append(baseline is null ? $" (no baseline at `{baselinePath ?? "none given"}`, so nothing is compared).\n\n" : $" measured {baseline.MeasuredAt:yyyy-MM-dd} on {baseline.Machine}.\n\n");
    if (!gateTimes)
    {
        md.Append("Timings are compared but not gated on this runner: its speed swings too far between runs for a 15% bar (decision 73). Sizes and working sets are gated.\n\n");
    }

    if (reportOnly.Count > 0)
    {
        md.Append(CultureInfo.InvariantCulture, $"Compared but not gated on this runner: {string.Join(", ", reportOnly.Select(k => $"`{k}`"))} (decision 79).\n\n");
    }

    md.Append("| Metric | Measured | Budget | Baseline | Change |\n|---|---:|---:|---:|---|\n");
    foreach (var metric in MetricCatalogue.All)
    {
        if (!report.Metrics.TryGetValue(metric.Key, out var value))
        {
            continue;
        }

        var budget = metric.Budget is { } b ? (value <= b ? "✓ " : "**over** ") + MetricCatalogue.Format(metric, b) : "";
        var baselineText = "";
        var change = "";
        if (baseline?.Metrics.TryGetValue(metric.Key, out var before) == true && before > 0)
        {
            baselineText = MetricCatalogue.Format(metric, before);
            var ratio = (value - before) / before;
            var over = ratio > MetricCatalogue.RegressionTolerance && value - before > metric.NoiseFloor;
            var gated = (gateTimes || metric.Unit != "ms") && !reportOnly.Contains(metric.Key);
            change = ratio.ToString("+0.0%;-0.0%;0.0%", CultureInfo.InvariantCulture) + (over ? gated ? " **regression**" : " over, not gated" : "");
            if (over && gated)
            {
                regressions.Add(metric.Key);
            }
        }

        md.Append(CultureInfo.InvariantCulture, $"| {metric.Description} | {MetricCatalogue.Format(metric, value)} | {budget} | {baselineText} | {change} |\n");
    }

    md.Append('\n');
    foreach (var (key, label) in new[] { ("cli.firstSendMs", "First `inu send` after unpacking"), ("app.firstStartMs", "First GUI launch after unpacking"), ("app.peakWorkingSetBytes", "GUI peak working set") })
    {
        if (report.Samples.TryGetValue(key, out var samples))
        {
            var unit = key.EndsWith("Bytes", StringComparison.Ordinal) ? MetricCatalogue.Get("app.idleWorkingSetBytes") : MetricCatalogue.Get("app.coldStartMs");
            md.Append(CultureInfo.InvariantCulture, $"- {label}: {MetricCatalogue.Format(unit, samples[0])}\n");
        }
    }

    return (md.Append('\n').ToString(), regressions);
}

static byte[] TwentyMbJson()
{
    // PLAN §4.9's "20 MB minified JSON": one line, the shape the GUI's stall tests use.
    var json = new StringBuilder((20 * 1024 * 1024) + 200).Append('[');
    for (var i = 0; json.Length < 20 * 1024 * 1024; i++)
    {
        json.Append(i > 0 ? "," : "").Append("{\"id\":").Append(i).Append(",\"name\":\"shiba ").Append(i).Append("\",\"tags\":[\"good\",\"dog\"]}");
    }

    return Encoding.UTF8.GetBytes(json.Append(']').ToString());
}

static Options? ParseArguments(string[] args)
{
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 0; i + 1 < args.Length; i += 2)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
        {
            return null;
        }

        values[args[i][2..]] = args[i + 1];
    }

    if (args.Length % 2 != 0 || !values.TryGetValue("package", out var package) || !values.TryGetValue("rid", out var rid) || !values.TryGetValue("out", out var output))
    {
        return null;
    }

    // A misspelt metric would quietly stay gated; refuse it instead.
    if (values.GetValueOrDefault("report-only", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Any(key => MetricCatalogue.All.All(m => m.Key != key)))
    {
        return null;
    }

    return new Options(
        Path.GetFullPath(package),
        rid,
        Path.GetFullPath(output),
        values.GetValueOrDefault("baseline"),
        values.GetValueOrDefault("record"),
        int.Parse(values.GetValueOrDefault("runs", "21"), CultureInfo.InvariantCulture),
        int.Parse(values.GetValueOrDefault("launches", "5"), CultureInfo.InvariantCulture),
        !string.Equals(values.GetValueOrDefault("gate-times", "true"), "false", StringComparison.OrdinalIgnoreCase),
        values.GetValueOrDefault("report-only", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal));
}

internal sealed record Options(string Package, string Rid, string Out, string? Baseline, string? Record, int Runs, int Launches, bool GateTimes, IReadOnlySet<string> ReportOnly);
