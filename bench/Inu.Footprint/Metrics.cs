using System.Globalization;
using System.Text.Json.Serialization;

namespace Inu.Footprint;

/// <summary>What one measurement is, its PLAN §4.9 budget if it has one, and how much noise a regression has to clear.</summary>
internal sealed record MetricDefinition(string Key, string Description, string Unit, double? Budget, double NoiseFloor);

/// <summary>Every metric the harness reports, in the order the report lists them.</summary>
internal static class MetricCatalogue
{
    public const double RegressionTolerance = 0.15;

    private const double Mb = 1024 * 1024;

    // A regression has to be more than 15% (decision 16) and more than its noise floor: a CLI send
    // of about 10 ms wobbles by a few milliseconds between runs of the same binary on one runner,
    // and 15% of it would fail CI on noise (decision 73).
    public static readonly IReadOnlyList<MetricDefinition> All =
    [
        new("cli.binaryBytes", "CLI: `inu` executable", "bytes", 25 * Mb, 0),
        new("cli.installBytes", "CLI: `bin/` folder, native library included", "bytes", null, 0),
        new("cli.coldSendMs", "CLI: `inu send` to loopback, cold, saving to history (median)", "ms", 75, 5),
        new("cli.coldSendNoSaveMs", "CLI: the same with `--no-save` (median)", "ms", null, 5),
        new("app.binaryBytes", "GUI: `INU` executable", "bytes", null, 0),
        new("app.installBytes", "GUI: whole install, `inu` included", "bytes", null, 0),
        new("app.coldStartMs", "GUI: launch to interactive window (median)", "ms", 1000, 100),
        new("app.idleWorkingSetBytes", "GUI: idle working set, one empty tab", "bytes", 120 * Mb, 5 * Mb),
        new("app.twentyMbShownMs", "GUI: send of a 20 MB minified JSON response to its preview on screen", "ms", 1500, 150),
        new("app.twentyMbWorkingSetBytes", "GUI: working set after showing that response", "bytes", 400 * Mb, 10 * Mb),
    ];

    public static MetricDefinition Get(string key) => All.Single(m => m.Key == key);

    /// <summary>
    /// Whether a metric's budget applies on this platform. Linux isn't a target, and under Xvfb most of
    /// the GUI's memory is Mesa's software OpenGL, so its working sets are measured and compared with
    /// the baseline but not held to PLAN's budget (decision 103).
    /// </summary>
    public static bool BudgetHolds(MetricDefinition metric, string rid) =>
        metric.Budget is not null
        && !(rid == "linux-x64" && metric.Key is "app.idleWorkingSetBytes" or "app.twentyMbWorkingSetBytes");

    public static string Format(MetricDefinition metric, double value) => metric.Unit switch
    {
        "bytes" => (value / Mb).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        "ms" => value.ToString(value < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>One run's measurements, and the details behind the medians. The baseline files are this shape too.</summary>
internal sealed record FootprintReport
{
    public required string Rid { get; init; }

    public required string Machine { get; init; }

    public required DateTimeOffset MeasuredAt { get; init; }

    public required Dictionary<string, double> Metrics { get; init; }

    /// <summary>Every sample behind a median, and the numbers that have no budget (first launch, peak working set).</summary>
    public Dictionary<string, double[]> Samples { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FootprintReport))]
internal sealed partial class FootprintJson : JsonSerializerContext;
