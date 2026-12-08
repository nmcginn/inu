namespace Inu.App.Tests;

/// <summary>
/// PLAN §4.9's time budgets as these tests check them (decision 79, the maintainer's call). The
/// budgets are set for INU itself, AOT-compiled on a mid-range laptop; these tests run a
/// JIT-compiled Debug build on CI's shared runners, which are slower, so they allow twice the time.
/// The footprint harness reports the AOT app against PLAN's own figures (decision 73).
/// </summary>
internal static class CiBudgets
{
    public const double TimeFactor = 2;

    /// <summary>PLAN §4.9: a 20 MB minified JSON response, from last byte to first visible preview.</summary>
    public static readonly TimeSpan LastByteToPreview = TimeSpan.FromMilliseconds(1_500 * TimeFactor);

    /// <summary>CLAUDE.md and PLAN §4.9: no UI-thread stall over 50 ms.</summary>
    public static readonly TimeSpan UiStall = TimeSpan.FromMilliseconds(50 * TimeFactor);

    /// <summary>PLAN §4.9: a CLI request appearing in an open GUI.</summary>
    public static readonly TimeSpan CliRequestInGui = TimeSpan.FromMilliseconds(1_500 * TimeFactor);
}
