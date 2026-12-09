using Avalonia.Headless.XUnit;
using Inu.Testing;

namespace Inu.App.Tests;

/// <summary>
/// The probe can't pass by measuring nothing: it sees a stall that is there, and doesn't invent one.
/// In the stall tests' collection, which runs alone: every headless test shares one UI thread, so
/// another test's work there would be measured here as a stall that isn't the one under test.
/// Performance tests (decision 93): what they check is timed, so CI reports them without gating.
/// </summary>
[Collection(nameof(UiStallTests))]
[Trait("Category", "Performance")]
public sealed class DispatcherStallProbeTests
{
    /// <summary>
    /// Longer than the stall tests' bar, so these show the probe catching a stall the bar would fail
    /// on, and a runner's own hiccups (60 to 70 ms seen on an idle UI thread) can't pass for one.
    /// </summary>
    private static readonly TimeSpan Block = CiBudgets.UiStall.Allowed + TimeSpan.FromMilliseconds(100);

    private static readonly double BarMs = CiBudgets.UiStall.AllowedMs;

    [AvaloniaFact]
    public async Task The_probe_reports_a_deliberate_block_of_the_UI_thread_longer_than_the_bar()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start sampling");

        // Deliberately blocking: this is the stall the probe exists to catch.
#pragma warning disable CA1849
        Thread.Sleep(Block);
#pragma warning restore CA1849
        await probe.SampleOnAsync(5, because: "the probe to sample after the block");
        probe.Dispose();

        Assert.InRange(probe.WorstStall.TotalMilliseconds, BarMs, Block.TotalMilliseconds + 5_000);
    }

    /// <summary>
    /// Waiting for a total of samples after a block returned at once when the probe was already
    /// past it, before the job queued behind the block had run, and the block went unmeasured: on
    /// Windows once the probe sampled every 2 ms there (decision 89).
    /// </summary>
    [AvaloniaFact]
    public async Task A_block_is_measured_however_many_samples_came_before_it()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 40, because: "40 samples before the block");

#pragma warning disable CA1849
        Thread.Sleep(Block);
#pragma warning restore CA1849
        await probe.SampleOnAsync(1, because: "the job queued behind the block");
        probe.Dispose();

        Assert.InRange(probe.WorstStall.TotalMilliseconds, BarMs, Block.TotalMilliseconds + 5_000);
    }

    [AvaloniaFact]
    public async Task An_idle_UI_thread_shows_no_stall()
    {
        using var probe = new DispatcherStallProbe();
        var samples = 0;
        await AppTestKit.WaitUntilAsync(() => (samples = probe.Samples) > 50, because: "50 samples");
        probe.Dispose();

        Assert.True(probe.WorstStall.TotalMilliseconds < BarMs, $"worst {probe.WorstStall.TotalMilliseconds} ms over {samples} samples");
    }

    [AvaloniaFact]
    public async Task The_probe_counts_each_separate_stall()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start sampling");

#pragma warning disable CA1849
        Thread.Sleep(Block);
        await probe.SampleOnAsync(5, because: "the probe to sample between the blocks");
        Thread.Sleep(Block);
#pragma warning restore CA1849
        await probe.SampleOnAsync(5, because: "the probe to sample after the blocks");
        probe.Dispose();

        Assert.Equal(2, probe.StallsOver(BarMs));
        // Two blocks measured as one would be at least twice as long as either.
        Assert.Equal(0, probe.StallsOver(2 * Block.TotalMilliseconds));
    }

    [AvaloniaFact]
    public async Task A_block_before_the_probe_has_warmed_up_is_not_counted()
    {
        // The probe's own start (its thread, and compiling its callback in a JIT-compiled host)
        // lands in its first samples; tests wait those out before doing anything.
        using var probe = new DispatcherStallProbe();
#pragma warning disable CA1849
        Thread.Sleep(Block);
#pragma warning restore CA1849
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 50, because: "50 samples");
        probe.Dispose();

        Assert.True(probe.WorstStall.TotalMilliseconds < BarMs, $"worst {probe.WorstStall.TotalMilliseconds} ms");
        Assert.Equal(0, probe.StallsOver(BarMs));
    }
}
