namespace Inu.Testing;

/// <summary>
/// PLAN §4.9's time budgets, and CLAUDE.md's 50 ms stall and 100 ms cancel bars, as the tests check
/// them (decision 80, the maintainer's call). The budgets are what INU itself is held to,
/// AOT-compiled on a mid-range laptop. The tests run a JIT-compiled Debug build on CI's shared,
/// undersized runners, where a whole test can be descheduled for a few hundred milliseconds, so
/// they allow five times the time: enough to stop failing on a slow runner, while a real regression
/// (work moved onto the UI thread, a cancel that waits for the server) still fails by seconds.
/// Every time limit in a test comes from here, never from a bare literal. The footprint harness
/// reports the AOT app against PLAN's own figures (decision 73).
/// </summary>
public static class CiBudgets
{
    public const double TimeFactor = 5;

    /// <summary>PLAN §4.9: a 20 MB minified JSON response, from last byte to first visible preview (1,500 ms).</summary>
    public static readonly TimeSpan LastByteToPreview = Scaled(1_500);

    /// <summary>CLAUDE.md and PLAN §4.9: no UI-thread stall over 50 ms.</summary>
    public static readonly TimeSpan UiStall = Scaled(50);

    /// <summary>PLAN §4.9: a CLI request appearing in an open GUI (1,500 ms).</summary>
    public static readonly TimeSpan CliRequestInGui = Scaled(1_500);

    /// <summary>CLAUDE.md: cancelling a request returns within 100 ms.</summary>
    public static readonly TimeSpan Cancel = Scaled(100);

    /// <summary>The failure message for a cancel that took <paramref name="elapsedMs"/>.</summary>
    public static string CancelTook(long elapsedMs) =>
        $"Cancelling took {elapsedMs} ms (CLAUDE.md: 100 ms; {Cancel.TotalMilliseconds:0} ms allowed in tests, decision 80).";

    private static TimeSpan Scaled(double budgetMs) => TimeSpan.FromMilliseconds(budgetMs * TimeFactor);
}
