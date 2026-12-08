using System.IO.Pipes;

namespace Inu.Core.Handoff;

/// <summary>How handing an id to a running GUI went.</summary>
public enum OpenDeliveryStatus
{
    /// <summary>The GUI answered that it has the id.</summary>
    Delivered,

    /// <summary>Nothing is listening: no GUI is running, or none has started listening yet.</summary>
    NoListener,

    /// <summary>Something is listening but didn't take the id; <see cref="OpenDelivery.Error"/> says how.</summary>
    Failed,

    /// <summary>The caller's token was cancelled (Ctrl+C).</summary>
    Cancelled,
}

/// <summary>How handing an id to a running GUI went, and why when it didn't.</summary>
public sealed record OpenDelivery(OpenDeliveryStatus Status, string? Error = null);

/// <summary>The CLI's side of the <c>inu open</c> handoff (decision 80): one message, one answer.</summary>
public static class OpenClient
{
    /// <summary>How long a listener has to answer once connected. It answers in milliseconds unless it is stuck.</summary>
    public const int AnswerTimeoutMs = 2_000;

    /// <summary>
    /// How long to wait for a connection. On macOS and Linux the pipe is a Unix socket, and a
    /// listening socket accepts into its backlog at once, so one attempt says whether anything is
    /// there. On Windows a pipe instance is briefly busy between two clients, so wait a little;
    /// .NET waits the whole time when nothing exists, which is the price of a launch there.
    /// </summary>
    private static int ConnectTimeoutMs => OperatingSystem.IsWindows() ? 200 : 0;

    /// <summary>Hands <paramref name="id"/> to the GUI listening on <paramref name="endpoint"/>.</summary>
    public static async Task<OpenDelivery> SendAsync(string endpoint, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var message = OpenMessage.Encode(id);
        try
        {
            await using var pipe = await TryConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            if (pipe is null)
            {
                return new OpenDelivery(OpenDeliveryStatus.NoListener);
            }

            using var answerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            answerTimeout.CancelAfter(AnswerTimeoutMs);
            try
            {
                await pipe.WriteAsync(message, answerTimeout.Token).ConfigureAwait(false);
                await pipe.FlushAsync(answerTimeout.Token).ConfigureAwait(false);

                var answer = new byte[OpenMessage.Acknowledgement.Length + 1];
                var length = 0;
                while (length < answer.Length)
                {
                    var read = await pipe.ReadAsync(answer.AsMemory(length), answerTimeout.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    length += read;
                    if (answer[length - 1] == (byte)'\n')
                    {
                        break;
                    }
                }

                return answer.AsSpan(0, length).SequenceEqual(OpenMessage.Acknowledgement)
                    ? new OpenDelivery(OpenDeliveryStatus.Delivered)
                    : new OpenDelivery(OpenDeliveryStatus.Failed, "INU is running but turned the request down. Are inu and INU from the same install?");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new OpenDelivery(
                    OpenDeliveryStatus.Failed,
                    $"INU is running but didn't answer within {AnswerTimeoutMs / 1000} seconds. If it has stopped responding, close it and run inu open again.");
            }
            catch (IOException e)
            {
                return new OpenDelivery(OpenDeliveryStatus.Failed, $"INU is running but the connection to it failed ({e.Message}). Try inu open again.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new OpenDelivery(OpenDeliveryStatus.Cancelled);
        }
    }

    /// <summary>
    /// A connected pipe, or <c>null</c> when nothing usable is listening. A stale socket file, a
    /// pipe another user holds, or one that can't be opened all mean the same here: there is no GUI
    /// of this user's to hand the id to, so the caller launches one.
    /// </summary>
    internal static async Task<NamedPipeClientStream?> TryConnectAsync(string endpoint, CancellationToken cancellationToken)
    {
        // CurrentUserOnly: the client refuses a pipe another user created, and on macOS and Linux
        // checks the socket's owner, so an id never goes to someone else's process.
        var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ConnectTimeoutMs, cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
