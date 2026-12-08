using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Inu.Testing;

/// <summary>
/// An HTTP proxy on loopback for the proxy tests (decision 56). It records every request head
/// exactly as it arrived, then does what a forward proxy does: a <c>CONNECT host:port</c> gets
/// <c>200 Connection established</c> and a byte-for-byte tunnel, and an absolute-form request
/// (<c>GET http://host:port/path HTTP/1.1</c>) is passed on in origin form with
/// <c>Proxy-Authorization</c> removed. Every upstream connection goes to 127.0.0.1 on the
/// requested port, whatever the host name, so no test leaves the machine.
/// </summary>
public sealed class LoopbackProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _acceptLoop;
    private int _connections;

    private LoopbackProxy()
    {
        _listener.Start();
        _acceptLoop = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary><c>127.0.0.1:port</c>, for <c>-x</c> or an environment variable.</summary>
    public string Address => $"127.0.0.1:{Port}";

    /// <summary>
    /// When set, a request without exactly this <c>Proxy-Authorization</c> value is answered
    /// <c>407 Proxy Authentication Required</c> with a small body, and the connection closes.
    /// </summary>
    public string? RequiredAuthorization { get; set; }

    /// <summary>When set, every <c>CONNECT</c> is answered with this status (403, 502, …) and a small body.</summary>
    public int? RefuseConnectWith { get; set; }

    /// <summary>Every request head received, in arrival order, exactly as it arrived.</summary>
    public ConcurrentQueue<byte[]> ReceivedHeads { get; } = new();

    /// <summary>The request heads as UTF-8 text.</summary>
    public IReadOnlyList<string> Heads => [.. ReceivedHeads.Select(h => Encoding.UTF8.GetString(h))];

    /// <summary>How many connections clients opened to the proxy.</summary>
    public int ConnectionCount => Volatile.Read(ref _connections);

    public static LoopbackProxy Start() => new();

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
            Interlocked.Increment(ref _connections);
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        await HandleAsync(client.GetStream(), _stopping.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                    {
                        // Either side went away; some tests do that on purpose.
                    }
                }
            });
        }
    }

    private async Task HandleAsync(NetworkStream client, CancellationToken stopping)
    {
        var head = await ReadHeadAsync(client, stopping).ConfigureAwait(false);
        if (head.Length == 0)
        {
            return;
        }

        ReceivedHeads.Enqueue(head);
        var text = Encoding.UTF8.GetString(head);
        var lines = text.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        var method = requestLine[0];
        var target = requestLine[1];

        if (RequiredAuthorization is { } required
            && !lines.Any(l => l.Equals("Proxy-Authorization: " + required, StringComparison.Ordinal)))
        {
            await RespondAndCloseAsync(client, 407, "Proxy Authentication Required", "Proxy-Authenticate: Basic realm=\"inu-test\"\r\n", "proxy credentials needed", stopping).ConfigureAwait(false);
            return;
        }

        if (method == "CONNECT")
        {
            if (RefuseConnectWith is { } status)
            {
                await RespondAndCloseAsync(client, status, "Refused", "", "tunnel refused by the test proxy", stopping).ConfigureAwait(false);
                return;
            }

            using var upstream = await ConnectUpstreamAsync(target, stopping).ConfigureAwait(false);
            await client.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), stopping).ConfigureAwait(false);
            await RelayAsync(client, upstream.GetStream(), stopping).ConfigureAwait(false);
            return;
        }

        // Absolute form: http://authority/path -> /path, credentials for the proxy removed.
        var uri = new Uri(target);
        var originLine = $"{method} {uri.PathAndQuery} {requestLine[2]}";
        var forwarded = new StringBuilder(originLine).Append("\r\n");
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            if (!line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
            {
                forwarded.Append(line).Append("\r\n");
            }
        }

        forwarded.Append("\r\n");
        using var origin = await ConnectUpstreamAsync($"{uri.Host}:{uri.Port}", stopping).ConfigureAwait(false);
        var originStream = origin.GetStream();
        await originStream.WriteAsync(Encoding.UTF8.GetBytes(forwarded.ToString()), stopping).ConfigureAwait(false);
        await RelayAsync(client, originStream, stopping).ConfigureAwait(false);
    }

    private static async Task<TcpClient> ConnectUpstreamAsync(string authority, CancellationToken stopping)
    {
        var port = int.Parse(authority[(authority.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture);
        var upstream = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        await upstream.ConnectAsync(IPAddress.Loopback, port, stopping).ConfigureAwait(false);
        return upstream;
    }

    /// <summary>Copies both ways until the client has finished and the server has answered.</summary>
    private static async Task RelayAsync(NetworkStream client, NetworkStream server, CancellationToken stopping)
    {
        async Task Pump(NetworkStream from, NetworkStream to)
        {
            try
            {
                await from.CopyToAsync(to, stopping).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
            {
            }

            try
            {
                to.Socket.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
            }
        }

        await Task.WhenAll(Pump(client, server), Pump(server, client)).ConfigureAwait(false);
    }

    private static async Task RespondAndCloseAsync(NetworkStream client, int status, string reason, string headers, string body, CancellationToken stopping)
    {
        var bytes = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\n{headers}Content-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        await client.WriteAsync(bytes, stopping).ConfigureAwait(false);
        client.Socket.Shutdown(SocketShutdown.Send);

        // Drain until the client closes, so closing never resets the answer away before it is read.
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        drain.CancelAfter(TimeSpan.FromSeconds(2));
        var buffer = new byte[4096];
        while (await client.ReadAsync(buffer, drain.Token).ConfigureAwait(false) > 0)
        {
        }
    }

    private static async Task<byte[]> ReadHeadAsync(NetworkStream stream, CancellationToken stopping)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (!(head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n'))
        {
            if (await stream.ReadAsync(one, stopping).ConfigureAwait(false) == 0)
            {
                break;
            }

            head.Add(one[0]);
        }

        return [.. head];
    }
}
