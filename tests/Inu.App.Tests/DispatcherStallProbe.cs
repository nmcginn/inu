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
/// <see cref="WorstStall"/> and <see cref="StallsOver"/>. The first <see cref="WarmUpSamples"/>
/// samples don't count: they time the probe's own start (its thread, and compiling its callback in
/// a JIT-compiled test host), not the UI thread's work, so tests wait for them before acting.
/// </remarks>
public sealed class DispatcherStallProbe : IDisposable
{
    /// <summary>Samples taken before the probe measures anything (decision 76).</summary>
    public const int WarmUpSamples = 5;

    private const int IntervalMs = 2;

    private readonly Thread _thread;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private volatile bool _stopping;
    private long _worstTicks;
    private int _samples;
    private int _outstanding;

    /// <summary>When the probe's own thread last ran, and the longest it went without running while a job was out.</summary>
    private long _lastRanTicks;
    private long _selfGapTicks;
    private readonly System.Collections.Concurrent.ConcurrentQueue<(double AtMs, double StallMs, string Gc)> _long = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(double AtMs, string What)> _marks = new();

    /// <summary>Notes a moment in the test, so <see cref="Timeline"/> shows which step a long stall followed.</summary>
    public void Mark(string what)
    {
        _marks.Enqueue((_clock.Elapsed.TotalMilliseconds, what));
        StallEvents.Log.Mark(what);
    }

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

    /// <summary>How many probe jobs ran, warm-up included: enough to trust <see cref="WorstStall"/>.</summary>
    public int Samples => Volatile.Read(ref _samples);

    /// <summary>
    /// Waits for <paramref name="count"/> more samples than the probe has taken when called. Call it
    /// after the step being measured and before reading the probe: one job is out at a time, so the
    /// one queued behind the step's last stall has run by then. Waiting for a total instead can
    /// return at once when the probe samples quickly, before that job has run, and miss the stall
    /// (decision 89).
    /// </summary>
    public async Task SampleOnAsync(int count, string because)
    {
        var seen = Samples;
        await AppTestKit.WaitUntilAsync(() => Samples >= seen + count, because: because);
    }

    /// <summary>How many separate stalls were longer than <paramref name="limitMs"/> (at least 15 ms).</summary>
    public int StallsOver(double limitMs) => _long.Count(l => l.StallMs > limitMs);

    public void Dispose()
    {
        _stopping = true;
        _thread.Join();
    }

    private void Run()
    {
        using var timer = new ProbeTimer();
        Volatile.Write(ref _lastRanTicks, _clock.ElapsedTicks);
        while (!_stopping)
        {
            // How long since this thread last ran: when it is about as long as a stall, the whole
            // process or machine stopped (a runner descheduling the test), not just the UI thread.
            var ran = _clock.ElapsedTicks;
            Max(ref _selfGapTicks, ran - Volatile.Read(ref _lastRanTicks));
            Volatile.Write(ref _lastRanTicks, ran);
            // One job in flight at a time: a stalled thread shows up as one late job, not a queue
            // of them each measuring the same stall.
            if (Interlocked.CompareExchange(ref _outstanding, 1, 0) == 0)
            {
                var posted = _clock.ElapsedTicks;
                Interlocked.Exchange(ref _selfGapTicks, 0);
                var pausedBefore = GC.GetTotalPauseDuration();
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        var late = _clock.ElapsedTicks - posted;
                        var lateMs = late * 1000.0 / Stopwatch.Frequency;
                        if (Interlocked.Increment(ref _samples) <= WarmUpSamples)
                        {
                            Volatile.Write(ref _outstanding, 0);
                            return;
                        }

                        if (lateMs > 15)
                        {
                            StallEvents.Log.Stall(lateMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            // How much of the stall the garbage collector spent with every thread paused: a
                            // stall that is mostly GC pause is the heap's doing, not the UI thread's work.
                            var gcPauseMs = (GC.GetTotalPauseDuration() - pausedBefore).TotalMilliseconds;
                            // The probe's thread may not have run since the process resumed, so the
                            // gap still open counts too.
                            var selfGap = Math.Max(Interlocked.Read(ref _selfGapTicks), _clock.ElapsedTicks - Volatile.Read(ref _lastRanTicks));
                            var selfGapMs = Math.Max(0, selfGap - (IntervalMs * Stopwatch.Frequency / 1000)) * 1000.0 / Stopwatch.Frequency;
                            _long.Enqueue((_clock.Elapsed.TotalMilliseconds - lateMs, lateMs, $"gc {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, paused {gcPauseMs:0} ms, probe thread also stopped {selfGapMs:0} ms"));
                        }

                        Max(ref _worstTicks, late);
                        Volatile.Write(ref _outstanding, 0);
                    },
                    DispatcherPriority.Send);
            }

            timer.Wait(IntervalMs);
        }
    }

    private static void Max(ref long target, long value)
    {
        long seen;
        while (value > (seen = Interlocked.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
