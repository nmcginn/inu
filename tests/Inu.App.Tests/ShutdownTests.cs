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
    private static Task<bool> Yes() => Task.FromResult(true);

    [Fact]
    public async Task A_shutdown_request_is_held_until_the_cleanup_has_finished_and_then_INU_shuts_down_once()
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(Yes, () => new ValueTask(cleanup.Task), () => Interlocked.Increment(ref shutdowns));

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
            Yes,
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
            Yes,
            () => ValueTask.FromException(new InvalidOperationException("a bug in the cleanup")),
            () => Interlocked.Increment(ref shutdowns));

        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());

        await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public async Task A_request_after_the_cleanup_is_let_through()
    {
        var shutdown = new ShutdownAfterCleanup(Yes, () => ValueTask.CompletedTask, () => { });
        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);

        var late = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, late);

        Assert.False(late.Cancel);
    }

    /// <summary>Decision 124: quitting with unsaved collection edits asks first, and Cancel keeps INU as it was.</summary>
    [Fact]
    public async Task A_quit_that_is_declined_runs_no_cleanup_keeps_INU_open_and_the_next_request_asks_again()
    {
        var answers = new Queue<bool>([false, true]);
        var asked = 0;
        var cleanups = 0;
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(
            () =>
            {
                asked++;
                return Task.FromResult(answers.Dequeue());
            },
            () =>
            {
                cleanups++;
                return ValueTask.CompletedTask;
            },
            () => shutdowns++);

        var first = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, first);
        Assert.True(first.Cancel);
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal((1, 0, 0), (asked, cleanups, shutdowns));

        var second = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, second);
        Assert.True(second.Cancel);
        await shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal((2, 1, 1), (asked, cleanups, shutdowns));
    }

    [Fact]
    public async Task Requests_while_asking_are_held_and_ask_once()
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = 0;
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(
            () =>
            {
                asked++;
                return answer.Task;
            },
            () => ValueTask.CompletedTask,
            () => shutdowns++);

        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());
        var asking = shutdown.CleaningUp!;
        await Task.Delay(10, Token);
        var again = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, again);

        Assert.True(again.Cancel);
        answer.SetResult(true);
        await asking.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(1, asked);
        Assert.Equal(1, shutdowns);
    }

    [Fact]
    public async Task An_ask_that_fails_keeps_INU_open_rather_than_lose_edits()
    {
        var shutdowns = 0;
        var shutdown = new ShutdownAfterCleanup(
            () => Task.FromException<bool>(new InvalidOperationException("a bug in the ask")),
            () => ValueTask.CompletedTask,
            () => shutdowns++);

        shutdown.OnShutdownRequested(null, new ShutdownRequestedEventArgs());

        await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token));
        Assert.Equal(0, shutdowns);

        // The next request asks again.
        var again = new ShutdownRequestedEventArgs();
        shutdown.OnShutdownRequested(null, again);
        Assert.True(again.Cancel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => shutdown.CleaningUp!.WaitAsync(TimeSpan.FromSeconds(10), Token));
    }
}
