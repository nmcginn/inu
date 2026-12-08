using System.Diagnostics.Tracing;

namespace Inu.App.Tests;

// TEMPORARY (M21 experiment): the probe's marks and stalls in an EventPipe trace, beside the sampled stacks. Removed before merge.
[EventSource(Name = "Inu-StallExperiment")]
internal sealed class StallEvents : EventSource
{
    public static readonly StallEvents Log = new();

    [Event(1)]
    public void Mark(string what) => WriteEvent(1, what);

    [Event(2)]
    public void Stall(double stallMs) => WriteEvent(2, stallMs);
}
