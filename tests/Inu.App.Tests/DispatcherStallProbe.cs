using System.Diagnostics;
using Avalonia.Threading;

namespace Inu.App.Tests;

/// <summary>
/// Measures the longest the UI thread went without running queued work (CLAUDE.md: no stall over
/// 50 ms, ever). A background thread posts a timestamped job to the dispatcher every few
/// milliseconds; how late each one runs is how long the UI thread was busy before it.
/// </summary>
/// <remarks>
/// Posted at <see cref="DispatcherPriority.Send"/>, the highest, so a probe job waits only for
/// whatever is already running on the UI thread, which is exactly a stall. Dispose it, then read
/// <see cref="WorstStall"/>.
/// </remarks>
public sealed class DispatcherStallProbe : IDisposable
{
    private const int IntervalMs = 2;

    private readonly Thread _thread;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile bool _stopping;
    private long _worstTicks;
    private int _samples;
    private int _outstanding;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(double AtMs, double StallMs, string Gc)> _long = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(double AtMs, string What)> _marks = new();

    /// <summary>Notes a moment in the test, so <see cref="Timeline"/> shows which step a long stall followed.</summary>
    public void Mark(string what) => _marks.Enqueue((_clock.Elapsed.TotalMilliseconds, what));

    /// <summary>Every stall over 15 ms and every mark, in order: what to read when a test fails.</summary>
    public string Timeline => string.Join(
        "; ",
        _long.Select(l => (l.AtMs, Text: $"stall {l.StallMs:0} ms ({l.Gc})"))
            .Concat(_marks.Select(m => (m.AtMs, Text: m.What)))
            .OrderBy(e => e.AtMs)
            .Select(e => $"{e.AtMs:0}: {e.Text}"));

    public DispatcherStallProbe()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "dispatcher-stall-probe" };
        _thread.Start();
    }

    public TimeSpan WorstStall => TimeSpan.FromTicks(Stopwatch.Frequency == TimeSpan.TicksPerSecond
        ? Interlocked.Read(ref _worstTicks)
        : (long)(Interlocked.Read(ref _worstTicks) * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));

    /// <summary>How many probe jobs ran: enough to trust <see cref="WorstStall"/>.</summary>
    public int Samples => Volatile.Read(ref _samples);

    public void Dispose()
    {
        _stopping = true;
        _thread.Join();
    }

    private void Run()
    {
        while (!_stopping)
        {
            // One job in flight at a time: a stalled thread shows up as one late job, not a queue
            // of them each measuring the same stall.
            if (Interlocked.CompareExchange(ref _outstanding, 1, 0) == 0)
            {
                var posted = _clock.ElapsedTicks;
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        var late = _clock.ElapsedTicks - posted;
                        var lateMs = late * 1000.0 / Stopwatch.Frequency;
                        if (lateMs > 15)
                        {
                            _long.Enqueue((_clock.Elapsed.TotalMilliseconds - lateMs, lateMs, $"gc {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}"));
                        }

                        long seen;
                        while (late > (seen = Interlocked.Read(ref _worstTicks)) && Interlocked.CompareExchange(ref _worstTicks, late, seen) != seen)
                        {
                        }

                        Interlocked.Increment(ref _samples);
                        Volatile.Write(ref _outstanding, 0);
                    },
                    DispatcherPriority.Send);
            }

            Thread.Sleep(IntervalMs);
        }
    }
}
