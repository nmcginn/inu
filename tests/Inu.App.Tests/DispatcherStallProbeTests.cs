using Avalonia.Headless.XUnit;

namespace Inu.App.Tests;

/// <summary>The probe can't pass by measuring nothing: it sees a stall that is there, and doesn't invent one.</summary>
public sealed class DispatcherStallProbeTests
{
    [AvaloniaFact]
    public async Task The_probe_reports_a_deliberate_120_ms_block_of_the_UI_thread()
    {
        using var probe = new DispatcherStallProbe();
        await AppTestKit.WaitUntilAsync(() => probe.Samples > 5, because: "the probe to start sampling");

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
}
