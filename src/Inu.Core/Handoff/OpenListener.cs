using System.IO.Pipes;
using Inu.Core.Storage;

namespace Inu.Core.Handoff;

/// <summary>Whether a GUI became the one that takes <c>inu open</c>'s ids.</summary>
public enum OpenListenStatus
{
    Listening,

    /// <summary>Another INU of this user's already listens; it keeps taking the ids.</summary>
    AlreadyListening,

    /// <summary>The endpoint couldn't be made; <see cref="OpenListenResult.Error"/> says why.</summary>
    Failed,
}

/// <summary>The listener when there is one, and why when there isn't.</summary>
public sealed record OpenListenResult(OpenListenStatus Status, OpenListener? Listener, string? Error = null);

/// <summary>
/// The GUI's side of the <c>inu open</c> handoff (decision 81). One listener per user: one pipe
/// instance, one connection at a time. Each connection may carry one well-formed
/// <see cref="OpenMessage"/>; the id goes to the callback and the client gets <c>ok\n</c>.
/// Anything else (a different verb, a malformed id, extra bytes, a message too long, nothing at all
/// within the time allowed) is dropped unanswered and the listener waits for the next connection.
/// </summary>
public sealed class OpenListener : IAsyncDisposable
{
    /// <summary>How long one connection may take to send its message and close, so a stuck client can't hold the pipe.</summary>
    public const int ConnectionTimeoutMs = 2_000;

    private readonly NamedPipeServerStream _server;
    private readonly Action<string> _onOpen;
    private readonly int _connectionTimeoutMs;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    private OpenListener(NamedPipeServerStream server, Action<string> onOpen, int connectionTimeoutMs)
    {
        _server = server;
        _onOpen = onOpen;
        _connectionTimeoutMs = connectionTimeoutMs;
    }

    /// <summary>
    /// Starts listening on <paramref name="endpoint"/> unless another INU already does.
    /// <paramref name="onOpen"/> runs on a thread-pool thread, once per accepted id, before the
    /// client is answered; it must not block.
    /// </summary>
    public static Task<OpenListenResult> StartAsync(string endpoint, IFileSystem fileSystem, Action<string> onOpen, CancellationToken cancellationToken) =>
        StartAsync(endpoint, fileSystem, onOpen, ConnectionTimeoutMs, cancellationToken);

    internal static async Task<OpenListenResult> StartAsync(
        string endpoint, IFileSystem fileSystem, Action<string> onOpen, int connectionTimeoutMs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(onOpen);

        if (Path.IsPathRooted(endpoint) && Path.GetDirectoryName(endpoint) is { Length: > 0 } directory)
        {
            // A socket in the data directory (OpenEndpoint), which a first run hasn't made yet.
            try
            {
                fileSystem.CreateDirectory(directory);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new OpenListenResult(OpenListenStatus.Failed, null, $"couldn't create '{directory}' for inu open's socket: {e.Message}");
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            // On a Unix socket, a new listener takes the path over from a running one, and the
            // older one deletes it on closing, leaving neither reachable. So ask first. Two INUs
            // starting in the same instant can both find nobody; Windows doesn't have that gap.
            await using var probe = await OpenClient.TryConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            if (probe is not null)
            {
                return new OpenListenResult(OpenListenStatus.AlreadyListening, null);
            }
        }

        NamedPipeServerStream server;
        try
        {
            // One instance: on Windows a second INU's attempt fails here, so the first keeps the
            // pipe. CurrentUserOnly limits it to this user, by ACL on Windows and by checking the
            // peer's user id on macOS and Linux.
            server = new NamedPipeServerStream(
                endpoint, PipeDirection.InOut, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return OperatingSystem.IsWindows()
                ? new OpenListenResult(OpenListenStatus.AlreadyListening, null, e.Message)
                : new OpenListenResult(OpenListenStatus.Failed, null, $"couldn't listen on '{endpoint}' for inu open: {e.Message}");
        }

        var listener = new OpenListener(server, onOpen, connectionTimeoutMs);
        listener._loop = Task.Run(listener.RunAsync, CancellationToken.None);
        return new OpenListenResult(OpenListenStatus.Listening, listener);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        // On macOS and Linux this deletes the socket file, so the next INU starts clean.
        await _server.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        var stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await _server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                await ServeAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException)
            {
                // A client that went away mid-message, or one that ran out of time. Pause briefly
                // so a pipe that keeps failing can't spin a core.
                try
                {
                    await Task.Delay(50, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            finally
            {
                TryDisconnect();
            }
        }
    }

    private async Task ServeAsync(CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(_connectionTimeoutMs);

        // One byte more than the longest message: reading it means the message is too long, and
        // nothing past that is ever read.
        var buffer = new byte[OpenMessage.MaxBytes + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await _server.ReadAsync(buffer.AsMemory(length), deadline.Token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
            if (buffer.AsSpan(0, length).Contains((byte)'\n'))
            {
                // The client waits for the answer after its newline, so a message is everything
                // up to it; bytes after it in the same read make it malformed.
                break;
            }
        }

        if (!OpenMessage.TryParse(buffer.AsSpan(0, length), out var id))
        {
            return;
        }

        _onOpen(id);
        await _server.WriteAsync(OpenMessage.Acknowledgement.ToArray(), deadline.Token).ConfigureAwait(false);
        await _server.FlushAsync(deadline.Token).ConfigureAwait(false);

        // Wait for the client to close before disconnecting: on Windows, disconnecting throws away
        // whatever the client hasn't read yet, the answer included.
        var rest = new byte[16];
        while (await _server.ReadAsync(rest, deadline.Token).ConfigureAwait(false) > 0)
        {
            // A well-behaved client sends nothing more; anything it does is ignored.
        }
    }

    private void TryDisconnect()
    {
        try
        {
            _server.Disconnect();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // Not connected, or the client already went.
        }
    }
}
