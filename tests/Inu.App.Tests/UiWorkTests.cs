using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using static Inu.App.Tests.AppTestKit;

namespace Inu.App.Tests;

/// <summary>
/// Decision 115: event handlers start async work through <see cref="UiWork"/> instead of being
/// <c>async void</c>. It must behave as those handlers did: the work starts at once, and a bug in it
/// still surfaces on the UI thread rather than vanishing.
/// </summary>
public sealed class UiWorkTests
{
    [AvaloniaFact]
    public void Work_runs_at_once_up_to_its_first_await()
    {
        var started = false;
        var resume = new TaskCompletionSource();

        UiWork.Start(async () =>
        {
            started = true;
            await resume.Task;
        });

        Assert.True(started, "A handler that marks its event handled after starting the work relies on this.");
        resume.SetResult();
    }

    [AvaloniaFact]
    public async Task A_failure_is_thrown_again_on_the_UI_thread_as_the_same_exception()
    {
        var bug = new InvalidOperationException("a bug in a handler's work");
        Exception? surfaced = null;
        void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
        {
            surfaced = e.Exception;
            e.Handled = true;
        }

        Dispatcher.UIThread.UnhandledException += OnUnhandled;
        try
        {
            UiWork.Start(async () =>
            {
                await Task.Yield();
                throw bug;
            });

            await WaitUntilAsync(() => surfaced is not null, because: "the failure to reach the UI thread");
            Assert.Same(bug, surfaced);
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= OnUnhandled;
        }
    }

    [AvaloniaFact]
    public void Cancelled_work_ends_quietly()
    {
        Exception? surfaced = null;
        void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
        {
            surfaced = e.Exception;
            e.Handled = true;
        }

        Dispatcher.UIThread.UnhandledException += OnUnhandled;
        try
        {
            var cancelled = new TaskCompletionSource();
            UiWork.Start(() => cancelled.Task);
            // The check after the work runs as it ends, so anything it posted is queued by now.
            cancelled.SetCanceled(Token);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(surfaced);
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= OnUnhandled;
        }
    }
}
