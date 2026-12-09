using System.Runtime.ExceptionServices;
using Avalonia.Threading;

namespace Inu.App;

/// <summary>
/// Starts async work from an event handler, which can't await it (decision 115). The work runs at
/// once, up to its first await, so a handler can still mark its event handled after starting it.
/// Nothing waits for it, which is why it's started here and not from an <c>async void</c> method:
/// that runs the same way, but reads as if something waited.
/// </summary>
internal static class UiWork
{
    /// <summary>
    /// Runs <paramref name="work"/>. If it fails, which is a bug (expected failures are values,
    /// CLAUDE.md), its exception is thrown again on the UI thread with its own stack trace, where an
    /// <c>async void</c> handler's would have gone, and ends INU the same way. Work that is cancelled
    /// ends quietly: cancellation is how INU stops work it no longer needs.
    /// </summary>
    public static void Start(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        work().ContinueWith(
            static task =>
            {
                var failure = task.Exception!.InnerExceptions is [var only] ? only : task.Exception;
                Dispatcher.UIThread.Post(() => ExceptionDispatchInfo.Throw(failure));
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
