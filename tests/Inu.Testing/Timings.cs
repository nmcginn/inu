using System.Globalization;
using System.Runtime.CompilerServices;

namespace Inu.Testing;

/// <summary>
/// Where a test's timing goes instead of an assertion (decision 93). A test checks what it guarantees
/// with ordinary assertions (the send came back cancelled, inu exited 130, the row appeared) and
/// hands the time it took to <see cref="Check"/>, which records it for the timing report and fails
/// the test only when asked to or when the time says the thing didn't really happen.
/// </summary>
/// <remarks>
/// <para><c>INU_TIMING_REPORT</c>, a directory: each test process appends one tab-separated line per
/// measurement to its own file there, which <c>scripts/timing-report.sh</c> turns into CI's summary
/// table and its warnings. Unset, nothing is written.</para>
/// <para><c>INU_GATE_TIMINGS=1</c>: a measurement over its allowance fails the test, for chasing a
/// regression locally and for the performance tests' own run, which CI reports without gating.</para>
/// </remarks>
public static class Timings
{
    /// <summary>
    /// Past this, a cancel that "took" the time didn't cancel: something else, a timeout or the
    /// server, ended the wait. That is a functional failure, so it fails the test whatever the setting.
    /// No runner's hiccup has come close: the worst seen was under 2 s (decision 80).
    /// </summary>
    public static readonly TimeSpan NeverHappened = TimeSpan.FromSeconds(10);

    private static readonly Lock Writing = new();

    /// <summary>True when a measurement over its allowance should fail the test (<c>INU_GATE_TIMINGS=1</c>).</summary>
    public static bool Gated => Environment.GetEnvironmentVariable("INU_GATE_TIMINGS") == "1";

    /// <summary>
    /// Records <paramref name="measured"/> against <paramref name="budget"/>. Fails the test when it is
    /// past <see cref="NeverHappened"/> (and ten times the allowance, for the budgets that are longer),
    /// or, with <see cref="Gated"/>, when it is over the allowance.
    /// </summary>
    /// <param name="detail">What a person chasing it would want next to the number, such as a stall timeline. One line in the report; whole in a failure message.</param>
    public static void Check(
        TimeBudget budget,
        TimeSpan measured,
        string? detail = null,
        [CallerMemberName] string test = "",
        [CallerFilePath] string file = "")
    {
        ArgumentNullException.ThrowIfNull(budget);
        var where = $"{Path.GetFileNameWithoutExtension(file.Replace('\\', '/').Split('/')[^1])}.{test}";
        Record(where, budget, measured.TotalMilliseconds, detail);
        if (Failure(budget, measured, Gated, detail) is { } failure)
        {
            throw new TimeoutException(failure);
        }
    }

    /// <summary>Why <paramref name="measured"/> fails the test, or null when it only goes in the report.</summary>
    public static string? Failure(TimeBudget budget, TimeSpan measured, bool gated, string? detail = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        var ms = measured.TotalMilliseconds;
        var message = string.Create(
            CultureInfo.InvariantCulture,
            $"{budget.Name} took {ms:0} ms (PLAN: {budget.PlanMs:0} ms; {budget.AllowedMs:0} ms allowed in tests, decision 80){(detail is null ? "" : ": " + detail)}");
        if (measured > NeverHappened && ms > budget.AllowedMs * 10)
        {
            return $"{message}. That long means it didn't happen, and something else ended the wait (decision 93).";
        }

        return gated && ms > budget.AllowedMs ? message + ". Failing because INU_GATE_TIMINGS=1 (decision 93)." : null;
    }

    private static void Record(string test, TimeBudget budget, double ms, string? detail)
    {
        if (Environment.GetEnvironmentVariable("INU_TIMING_REPORT") is not { Length: > 0 } directory)
        {
            return;
        }

        var line = string.Join(
            '\t',
            OneLine(test),
            OneLine(budget.Name),
            ms.ToString("0.0", CultureInfo.InvariantCulture),
            budget.PlanMs.ToString("0", CultureInfo.InvariantCulture),
            budget.AllowedMs.ToString("0", CultureInfo.InvariantCulture),
            OneLine(detail ?? "")) + "\n";

        // One file per process, so test projects running side by side never share one, and a lock
        // for the tests inside one process that run in parallel.
        lock (Writing)
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Join(directory, $"timings-{Environment.ProcessId}.tsv"), line);
        }
    }

    private static string OneLine(string text)
    {
        var flat = text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        return flat.Length <= 300 ? flat : flat[..297] + "...";
    }
}
