using Avalonia.Headless.XUnit;

namespace Inu.App.Tests;

/// <summary>
/// The probe can't pass by measuring nothing: it sees a stall that is there, and doesn't invent one.
/// In the stall tests' collection, which runs alone: every headless test shares one UI thread, so
/// another test's work there would be measured here as a stall that isn't the one under test.
/// </summary>
[Collection(nameof(UiStallTests))]
public sealed class DispatcherStallProbeTests
{
    [AvaloniaFact]
    public async Task The_probe_reports_a_deliberate_120_ms_block_of_the_UI_thread()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start sampling");

        // Deliberately blocking: this is the stall the probe exists to catch.
#pragma warning disable CA1849
        Thread.Sleep(120);
#pragma warning restore CA1849
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 10, because: "the probe to sample after the block");
        probe.Dispose();

        Assert.InRange(probe.WorstStall.TotalMilliseconds, 100, 1_000);
    }

    [AvaloniaFact]
    public async Task An_idle_UI_thread_shows_no_stall()
    {
        using var probe = new DispatcherStallProbe();
        var samples = 0;
        await AppTestKit.WaitUntilAsync(() => (samples = probe.Samples) > 50, because: "50 samples");
        probe.Dispose();

        Assert.True(probe.WorstStall.TotalMilliseconds < 50, $"worst {probe.WorstStall.TotalMilliseconds} ms over {samples} samples");
    }

    [AvaloniaFact]
    public async Task The_probe_counts_each_separate_stall()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > DispatcherStallProbe.WarmUpSamples, because: "the probe to start sampling");

#pragma warning disable CA1849
        Thread.Sleep(70);
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 15, because: "the probe to sample between the blocks");
        Thread.Sleep(70);
#pragma warning restore CA1849
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 25, because: "the probe to sample after the blocks");
        probe.Dispose();

        Assert.Equal(2, probe.StallsOver(50));
        Assert.Equal(0, probe.StallsOver(200));
    }

    [AvaloniaFact]
    public async Task A_block_before_the_probe_has_warmed_up_is_not_counted()
    {
        // The probe's own start (its thread, and compiling its callback in a JIT-compiled host)
        // lands in its first samples; tests wait those out before doing anything.
        using var probe = new DispatcherStallProbe();
#pragma warning disable CA1849
        Thread.Sleep(80);
#pragma warning restore CA1849
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 50, because: "50 samples");
        probe.Dispose();

        Assert.True(probe.WorstStall.TotalMilliseconds < 50, $"worst {probe.WorstStall.TotalMilliseconds} ms");
        Assert.Equal(0, probe.StallsOver(50));
    }
}
