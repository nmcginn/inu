using Avalonia.Controls.ApplicationLifetimes;

namespace Inu.App;

/// <summary>
/// Holds INU's exit until the window's cleanup has finished (decision 115). Avalonia raises
/// <c>ShutdownRequested</c> when the last window closes or the OS asks INU to quit, and waits for
/// nothing a handler starts: an async handler returns at its first await, the main loop ends, and
/// <c>Main</c> returns with the cleanup cut off part way (the history poller, the collection
/// watchers, and the <c>inu open</c> listener's socket file). So the first request is cancelled, the
/// cleanup runs, and then <paramref name="shutDown"/> ends INU: Avalonia's <c>Shutdown()</c>, which
/// doesn't raise the event again.
/// </summary>
internal sealed class ShutdownAfterCleanup(Func<ValueTask> cleanup, Action shutDown)
{
    private Task? _cleaningUp;
    private bool _cleanedUp;

    /// <summary>The cleanup and the shutdown after it, once a request has started them.</summary>
    public Task? CleaningUp => _cleaningUp;

    public void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_cleanedUp)
        {
            return;
        }

        // Every request until the cleanup is done is held, but the cleanup runs once.
        e.Cancel = true;
        _cleaningUp ??= CleanUpThenShutDownAsync();
    }

    private async Task CleanUpThenShutDownAsync()
    {
        // After the handler returns, so Avalonia finishes refusing this request before the
        // shutdown that replaces it starts, even when the cleanup has nothing to wait for.
        await Task.Yield();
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
