using System.Globalization;
using System.IO.Pipes;

namespace Inu.Testing;

/// <summary>
/// Pipes for testing the <c>inu open</c> handoff (decision 81) without touching the real one: a
/// fresh endpoint per test, a client that sends raw bytes, and listeners that misbehave.
/// </summary>
public static class HandoffPipes
{
    /// <summary>An endpoint no other test and no real INU uses. Short, so its socket path fits on macOS.</summary>
    public static string UniqueEndpoint() =>
        "inu-test-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// Connects to <paramref name="endpoint"/>, writes <paramref name="bytes"/> (optionally in two
    /// parts), and returns everything the listener wrote back before closing the connection.
    /// </summary>
    public static async Task<byte[]> ExchangeAsync(string endpoint, byte[] bytes, CancellationToken cancellationToken, int splitAt = -1)
    {
        await using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5_000, cancellationToken);
        try
        {
            if (splitAt > 0)
            {
                await pipe.WriteAsync(bytes.AsMemory(0, splitAt), cancellationToken);
                await pipe.FlushAsync(cancellationToken);
                await Task.Delay(50, cancellationToken);
                await pipe.WriteAsync(bytes.AsMemory(splitAt), cancellationToken);
            }
            else
            {
                await pipe.WriteAsync(bytes, cancellationToken);
            }

            await pipe.FlushAsync(cancellationToken);
        }
        catch (IOException)
        {
            // The listener hung up part-way through a message it had already refused.
        }

        using var answer = new MemoryStream();
        var buffer = new byte[256];
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(10_000);
            int read;
            while ((read = await pipe.ReadAsync(buffer, timeout.Token)) > 0)
            {
                await answer.WriteAsync(buffer.AsMemory(0, read), timeout.Token);

                // Close once an answer line is complete, as the real client does, so the listener moves on.
                if (buffer[read - 1] == (byte)'\n')
                {
                    break;
                }
            }
        }
        catch (IOException)
        {
            // Hung up: the answer is whatever came before.
        }

        return answer.ToArray();
    }

    /// <summary>
    /// A listener that accepts connections and then behaves as <paramref name="answer"/> says:
    /// <c>null</c> never answers (a stuck GUI); anything else is written back as the answer.
    /// </summary>
    public static async Task<IAsyncDisposable> MisbehavingListenerAsync(string endpoint, byte[]? answer)
    {
        var server = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var stop = new CancellationTokenSource();
        var loop = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await server.WaitForConnectionAsync(stop.Token);
                    var buffer = new byte[64];
                    _ = await server.ReadAsync(buffer, stop.Token);
                    if (answer is null)
                    {
                        await Task.Delay(Timeout.Infinite, stop.Token);
                    }

                    await server.WriteAsync(answer, stop.Token);
                    await server.FlushAsync(stop.Token);
                    while (await server.ReadAsync(buffer, stop.Token) > 0)
                    {
                    }

                    server.Disconnect();
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException)
            {
            }
        });
        await Task.Yield();
        return new Stopper(server, stop, loop);
    }

    private sealed class Stopper(NamedPipeServerStream server, CancellationTokenSource stop, Task loop) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            await loop;
            await server.DisposeAsync();
            stop.Dispose();
        }
    }

    /// <summary>A directory under the temporary directory, short enough for a socket path inside it.</summary>
    public static string ShortTemporaryDirectory() =>
        Path.Combine(Path.GetTempPath(), "inu-h-" + Guid.NewGuid().ToString("N")[..8].ToString(CultureInfo.InvariantCulture));
}
