using Inu.Testing;

namespace Inu.Core.Tests;

/// <summary>
/// Inu.Testing's <see cref="Timings"/> decides whether a timing fails a build (decision 93), so what
/// it lets through is tested like anything else that gates CI. Here because every test project
/// references Inu.Testing and this one has no UI thread to wait for.
/// </summary>
public sealed class TimingsTests
{
    private static readonly TimeBudget Cancel = CiBudgets.Cancel;

    [Fact]
    public void A_slow_runner_over_the_allowance_is_reported_not_failed()
    {
        Assert.Null(Timings.Failure(Cancel, TimeSpan.FromMilliseconds(Cancel.AllowedMs * 4), gated: false));
    }

    [Fact]
    public void With_timings_gated_a_measurement_over_the_allowance_fails_and_says_why()
    {
        var failure = Timings.Failure(Cancel, TimeSpan.FromMilliseconds(Cancel.AllowedMs + 1), gated: true, detail: "3 stalls");

        Assert.NotNull(failure);
        Assert.Contains("cancel took 501 ms (PLAN: 100 ms; 500 ms allowed in tests", failure, StringComparison.Ordinal);
        Assert.Contains("3 stalls", failure, StringComparison.Ordinal);
        Assert.Contains("INU_GATE_TIMINGS=1", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void With_timings_gated_a_measurement_within_the_allowance_passes()
    {
        Assert.Null(Timings.Failure(Cancel, Cancel.Allowed, gated: true));
    }

    [Fact]
    public void A_cancel_that_took_longer_than_never_happened_fails_even_ungated()
    {
        var failure = Timings.Failure(Cancel, Timings.NeverHappened + TimeSpan.FromMilliseconds(1), gated: false);

        Assert.NotNull(failure);
        Assert.Contains("didn't happen", failure, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_budget_is_not_failed_ungated_until_ten_times_its_allowance()
    {
        // 7.5 s allowed for the 20 MB preview: 11 s is slow, not broken.
        var preview = CiBudgets.LastByteToPreview;

        Assert.Null(Timings.Failure(preview, TimeSpan.FromSeconds(11), gated: false));
        Assert.NotNull(Timings.Failure(preview, TimeSpan.FromMilliseconds((preview.AllowedMs * 10) + 1), gated: false));
    }

    [Fact]
    public void A_timeout_is_allowed_its_own_length_and_a_cancel_on_top()
    {
        var timeout = CiBudgets.TimeoutFires(300);

        Assert.Equal(400, timeout.PlanMs);
        Assert.Equal(800, timeout.AllowedMs);
    }
}
