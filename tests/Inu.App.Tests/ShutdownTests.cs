using Avalonia.Controls.ApplicationLifetimes;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// Decision 115: INU exits only once the window's cleanup has finished. Avalonia waits for nothing a
/// <c>ShutdownRequested</c> handler starts, so a handler that awaited the cleanup let INU exit with it
/// cut off part way.
/// </summary>
public sealed class ShutdownTests
{
    [Fact]
    public async Task A_shutdown_request_is_held_until_the_cleanup_has_finished_and_then_INU_shuts_down_once()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(() => new ValueTask(cleanup.Task), () => Interlocked.Increment(ref shutdowns));

        var request = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, request);

        Assert.True(request.Cancel, "Avalonia would have ended the main loop with the cleanup still running.");
        Assert.False(shutdown.CleaningUp!.IsCompleted);
        Assert.Equal(0, shutdowns);

        cleanup.SetResult();
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public async Task Requests_while_cleaning_up_are_held_too_and_the_cleanup_runs_once()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanups = 0;
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(
            () =>
            {
                Interlocked.Increment(ref cleanups);
                return new ValueTask(cleanup.Task);
            },
            () => Interlocked.Increment(ref shutdowns));

        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());
        var second = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, second);

        Assert.True(second.Cancel);
        cleanup.SetResult();
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(1, cleanups);
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public async Task A_cleanup_that_fails_still_shuts_INU_down()
    {
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(
            () => ValueTask.FromException(new InvalidOperationException("a bug in the cleanup")),
            () => Interlocked.Increment(ref shutdowns));

        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());

        await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public async Task A_request_after_the_cleanup_is_let_through()
    {
        var shutdown = new ShutdownAfterCleanup(() => ValueTask.CompletedTask, () => { });
        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);

        var late = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, late);

        Assert.False(late.Cancel);
    }
}
