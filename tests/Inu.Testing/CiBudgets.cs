namespace Inu.Testing;

/// <summary>A time the tests measure: PLAN's or CLAUDE.md's figure for INU itself, and what a test run allows.</summary>
/// <param name="Name">What is timed, as the timing report lists it.</param>
/// <param name="PlanMs">The figure INU itself is held to: AOT-compiled, on a mid-range laptop.</param>
/// <param name="AllowedMs">What a JIT-compiled Debug test run on a shared CI runner is allowed before the report flags it.</param>
public sealed record TimeBudget(string Name, double PlanMs, double AllowedMs)
{
    public TimeSpan Allowed => TimeSpan.FromMilliseconds(AllowedMs);
}

/// <summary>
/// PLAN §4.9's time budgets, and CLAUDE.md's 50 ms stall and 100 ms cancel bars, as the tests measure
/// them. The tests run a JIT-compiled Debug build on CI's shared, undersized runners, where a whole
/// test can be descheduled for a few hundred milliseconds, so they allow five times the time
/// (decision 80) before the timing report flags a measurement. Since decision 93 a timing never
/// fails a test on its own: <see cref="Timings.Check"/> records it, and only the functional
/// assertions around it gate CI. Every time a test checks comes from here, never from a bare literal.
/// </summary>
public static class CiBudgets
{
    public const double TimeFactor = 5;

    /// <summary>PLAN §4.9: a 20 MB minified JSON response, from last byte to first visible preview (1,500 ms).</summary>
    public static readonly TimeBudget LastByteToPreview = Scaled("20 MB JSON: last byte to preview", 1_500);

    /// <summary>CLAUDE.md and PLAN §4.9: no UI-thread stall over 50 ms.</summary>
    public static readonly TimeBudget UiStall = Scaled("worst UI-thread stall", 50);

    /// <summary>PLAN §4.9: a CLI request appearing in an open GUI (1,500 ms).</summary>
    public static readonly TimeBudget CliRequestInGui = Scaled("CLI request appearing in the GUI", 1_500);

    /// <summary>CLAUDE.md: cancelling a request returns within 100 ms.</summary>
    public static readonly TimeBudget Cancel = Scaled("cancel", 100);

    /// <summary>
    /// Ctrl+C to a separate <c>inu</c> process's exit. The request stops within 100 ms (<see cref="Cancel"/>);
    /// this adds a JIT-mode runtime's teardown and whatever is watching for the exit (kill(1), or the
    /// Windows console probe), so it allows more.
    /// </summary>
    public static readonly TimeBudget CtrlCToExit = new("Ctrl+C to the process's exit", 100, 2_000);

    /// <summary>
    /// A timeout of <paramref name="timeoutMs"/> ending the request: a timeout is a cancellation, so
    /// the request ends within <see cref="Cancel"/> of it firing.
    /// </summary>
    public static TimeBudget TimeoutFires(int timeoutMs) =>
        new($"a {timeoutMs} ms timeout ending the request", timeoutMs + Cancel.PlanMs, timeoutMs + Cancel.AllowedMs);

    private static TimeBudget Scaled(string name, double budgetMs) => new(name, budgetMs, budgetMs * TimeFactor);
}
