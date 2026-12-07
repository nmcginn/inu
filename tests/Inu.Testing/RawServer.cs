using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Inu.Testing;

/// <summary>
/// A loopback TCP server that writes whatever bytes a test scripts: mixed-case and duplicate
/// response headers, bare-LF lines, a body cut short, garbage instead of a status line. Kestrel
/// is too correct to send most of these, which is the point.
/// </summary>
public sealed class RawServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<RawConnection, Task> _handler;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _acceptLoop;

    private RawServer(Func<RawConnection, Task> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _acceptLoop = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Every request head read with <see cref="RawConnection.ReadRequestHeadAsync"/>, in arrival order.</summary>
    public ConcurrentQueue<byte[]> ReceivedHeads { get; } = new();

    /// <summary>The one request head received, as text (UTF-8).</summary>
    public string SingleHead => ReceivedHeads.Count == 1 && ReceivedHeads.TryPeek(out var head)
        ? Encoding.UTF8.GetString(head)
        : throw new InvalidOperationException($"Expected exactly one request head; got {ReceivedHeads.Count}.");

    /// <summary>Runs <paramref name="handler"/> for each connection, then closes it.</summary>
    public static RawServer Start(Func<RawConnection, Task> handler) => new(handler);

    /// <summary>Reads the request head, then writes <paramref name="response"/> and closes.</summary>
    public static RawServer Responding(string response) => Responding(Encoding.Latin1.GetBytes(response));

    public static RawServer Responding(byte[] response) => Start(async connection =>
    {
        await connection.ReadRequestHeadAsync().ConfigureAwait(false);
        await connection.WriteAsync(response).ConfigureAwait(false);
    });

    public string Url(string pathAndQuery) => $"http://127.0.0.1:{Port}{pathAndQuery}";

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        _stopping.Dispose();
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stopping.Token).ConfigureAwait(false);
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var connection = new RawConnection(client.GetStream(), ReceivedHeads.Enqueue, _stopping.Token);
                        await _handler(connection).ConfigureAwait(false);
                        await connection.CloseGracefullyAsync().ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                    {
                        // The client went away first, which some tests do on purpose.
                    }
                }
            });
        }
    }
}

/// <summary>One accepted connection in a <see cref="RawServer"/>.</summary>
public sealed class RawConnection(NetworkStream stream, Action<byte[]> record, CancellationToken stopping)
{
    public NetworkStream Stream { get; } = stream;

    public CancellationToken Stopping { get; } = stopping;

    /// <summary>Reads up to and including the blank line that ends the request head, and returns it.</summary>
    public async Task<byte[]> ReadRequestHeadAsync()
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (!EndsWithBlankLine(head))
        {
            if (await Stream.ReadAsync(one, Stopping).ConfigureAwait(false) == 0)
            {
                break;
            }

            head.Add(one[0]);
        }

        byte[] bytes = [.. head];
        record(bytes);
        return bytes;
    }

    public Task WriteAsync(string text) => WriteAsync(Encoding.Latin1.GetBytes(text));

    public async Task WriteAsync(byte[] bytes)
    {
        await Stream.WriteAsync(bytes, Stopping).ConfigureAwait(false);
        await Stream.FlushAsync(Stopping).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends FIN, then reads whatever the client still sends until it closes. Closing with unread
    /// bytes in the receive buffer would send a reset instead, which can destroy the response
    /// before the client reads it.
    /// </summary>
    public async Task CloseGracefullyAsync()
    {
        Stream.Socket.Shutdown(SocketShutdown.Send);
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(Stopping);
        drain.CancelAfter(TimeSpan.FromSeconds(2));
        var buffer = new byte[16 * 1024];
        while (await Stream.ReadAsync(buffer, drain.Token).ConfigureAwait(false) > 0)
        {
        }
    }

    private static bool EndsWithBlankLine(List<byte> bytes) =>
        bytes.Count >= 4 && bytes[^4] == '\r' && bytes[^3] == '\n' && bytes[^2] == '\r' && bytes[^1] == '\n';
}
