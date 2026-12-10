using Avalonia.Controls.ApplicationLifetimes;

namespace Inu.App;

/// <summary>
/// Asks whether INU may quit, then holds its exit until the window's cleanup has finished
/// (decisions 115, 124). Avalonia raises <c>ShutdownRequested</c> when the last window closes or the
/// OS asks INU to quit (Cmd+Q on macOS), and waits for nothing a handler starts: an async handler
/// returns at its first await, the main loop ends, and <c>Main</c> returns with the cleanup cut off
/// part way (the history poller, the collection watchers, and the <c>inu open</c> listener's socket
/// file). So every request is cancelled; the first asks <paramref name="mayQuit"/> (collection tabs
/// with unsaved edits), and if the answer is yes the cleanup runs and then <paramref name="shutDown"/>
/// ends INU: Avalonia's <c>Shutdown()</c>, which doesn't raise the event again. If it's no, INU
/// stays open, and the next request asks again.
/// </summary>
internal sealed class ShutdownAfterCleanup(Func<Task<bool>> mayQuit, Func<ValueTask> cleanup, Action shutDown)
{
    private Task? _quitting;
    private bool _cleanedUp;

    /// <summary>The last ask, and the cleanup and shutdown after it, once a request has started them; for tests.</summary>
    public Task? CleaningUp => _quitting;

    public void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_cleanedUp)
        {
            return;
        }

        // Every request until the cleanup is done is held. One asked while another is being
        // answered, or cleaned up after, joins it; one after an answer of no asks again.
        e.Cancel = true;
        if (_quitting is not { IsCompleted: false })
        {
            _quitting = AskThenShutDownAsync();
        }
    }

    private async Task AskThenShutDownAsync()
    {
        // After the handler returns, so Avalonia finishes refusing this request before the
        // shutdown that replaces it starts, even when there is nothing to wait for.
        await Task.Yield();

        // On the UI thread, where the question is shown. Declined, INU stays open; failing (a bug),
        // it stays open too, rather than lose edits.
        if (!await mayQuit().ConfigureAwait(true))
        {
            return;
        }

        try
        {
            // Back on the UI thread afterwards, where Shutdown() must be called.
            await cleanup().ConfigureAwait(true);
        }
        finally
        {
            // A cleanup that throws is a bug; INU exits all the same, as it did before.
            _cleanedUp = true;
            shutDown();
        }
    }
}
