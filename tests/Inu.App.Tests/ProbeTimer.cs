using System.Runtime.InteropServices;

namespace Inu.App.Tests;

/// <summary>
/// The stall probe's wait between samples. <see cref="Thread.Sleep(int)"/> waits at least one
/// timer tick, and Windows' tick is about 15.6 ms unless something in the process has asked for
/// more, so a 2 ms sleep there usually took 15 ms: the probe sampled seven times less often than
/// it meant to, under-reported each stall by up to a tick, and how much varied from run to run
/// (decision 89). On Windows it waits on a high-resolution waitable timer instead, which keeps to
/// about the interval asked for and leaves every other timer in the process as it was.
/// </summary>
internal sealed partial class ProbeTimer : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x2;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly nint _timer;

    public ProbeTimer()
    {
        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("INU_PROBE_PLAIN_SLEEP") != "1")
        {
            // Zero on Windows before 10 version 1803, which has no high-resolution timers: then
            // the probe sleeps as before.
            _timer = CreateWaitableTimerEx(0, 0, CreateWaitableTimerHighResolution, TimerAllAccess);
        }
    }

    public void Wait(int milliseconds)
    {
        // Relative due times are negative, in units of 100 ns.
        var due = -milliseconds * 10_000L;
        if (_timer == 0 || !SetWaitableTimer(_timer, in due, 0, 0, 0, false))
        {
            Thread.Sleep(milliseconds);
            return;
        }

        _ = WaitForSingleObject(_timer, Infinite);
    }

    public void Dispose()
    {
        if (_timer != 0)
        {
            _ = CloseHandle(_timer);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static partial nint CreateWaitableTimerEx(nint attributes, nint name, uint flags, uint access);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, in long dueTime, int periodMs, nint completion, nint completionArgument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
