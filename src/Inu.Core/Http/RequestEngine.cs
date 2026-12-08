using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Inu.Core.Http;

/// <summary>
/// Sends a <see cref="RequestSpec"/> exactly as written and captures exactly what came back.
/// It speaks HTTP/1.1 itself over a socket and <see cref="SslStream"/>, because
/// <c>SocketsHttpHandler</c> re-cases known header names, merges duplicates, reorders headers,
/// and adds <c>Host</c> and <c>Content-Length</c> on its own (decision 27). Owning the connection
/// also makes every timing phase measurable. Both front ends call this, so they cannot differ.
/// </summary>
/// <remarks>Every expected failure comes back as a <see cref="SendOutcome"/>; an exception means a bug.</remarks>
/// <param name="resolver">DNS.</param>
/// <param name="time">The clock every phase is timed with.</param>
/// <param name="spill">Where a response body over 8 MB goes instead of memory (decision 69). Both
/// front ends pass one; without it every body is held in memory, as before M19.</param>
public sealed class RequestEngine(IHostResolver resolver, TimeProvider time, SpillSettings? spill = null)
{
    public async Task<SendResult> SendAsync(RequestSpec request, SendOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        if (!RequestUrl.TryParse(request.Url, out var url, out var urlError))
        {
            return new SendResult(SendOutcome.InvalidRequest, [], urlError);
        }

        using var timeout = options.TimeoutMs is int ms
            ? new CancellationTokenSource(TimeSpan.FromMilliseconds(ms), time)
            : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        var exchanges = new List<Exchange>();
        while (true)
        {
            var hop = await SendOneAsync(request, url, options, linked.Token).ConfigureAwait(false);
            exchanges.Add(hop.Exchange);

            if (hop.Outcome is HopOutcome.Aborted)
            {
                return cancellationToken.IsCancellationRequested
                    ? new SendResult(SendOutcome.Cancelled, exchanges, "The request was cancelled.")
                    : new SendResult(
                        SendOutcome.TimedOut,
                        exchanges,
                        $"No complete response within {options.TimeoutMs} ms ({hop.Phase}). The server may be slow or not answering; check it, or allow more time.");
            }

            if (hop.Outcome is not HopOutcome.Completed)
            {
                return new SendResult((SendOutcome)hop.Outcome, exchanges, hop.Error);
            }

            var response = hop.Exchange.Response!;
            if (!options.FollowRedirects || !RedirectRewriter.IsRedirect(response))
            {
                return new SendResult(SendOutcome.Completed, exchanges, null);
            }

            if (exchanges.Count > options.MaxRedirects)
            {
                return new SendResult(
                    SendOutcome.RedirectStopped,
                    exchanges,
                    $"Stopped after following {options.MaxRedirects} redirects; the server may be redirecting in a loop. "
                    + $"The last one pointed to '{response.HeaderValues("Location").First()}'.");
            }

            if (!RedirectRewriter.TryRewrite(request, url, response, options, out var next, out var nextUrl, out var redirectError))
            {
                return new SendResult(SendOutcome.RedirectStopped, exchanges, redirectError);
            }

            (request, url) = (next, nextUrl);
        }
    }

    private enum HopOutcome
    {
        Completed = SendOutcome.Completed,
        InvalidRequest = SendOutcome.InvalidRequest,
        DnsFailed = SendOutcome.DnsFailed,
        ConnectFailed = SendOutcome.ConnectFailed,
        TlsFailed = SendOutcome.TlsFailed,
        ConnectionLost = SendOutcome.ConnectionLost,
        ProtocolError = SendOutcome.ProtocolError,
        TunnelFailed = SendOutcome.TunnelFailed,
        TempFileFailed = SendOutcome.TempFileFailed,

        /// <summary>The token fired: the caller cancelled or the timeout passed; <see cref="SendAsync"/> tells which.</summary>
        Aborted = -1,
    }

    private sealed record Hop(HopOutcome Outcome, Exchange Exchange, string? Error, string Phase);

    /// <summary>The timestamps of one hop; each phase is measured between two of them, or left null.</summary>
    private sealed class Clock(TimeProvider time)
    {
        public long Start { get; } = time.GetTimestamp();

        public TimeSpan? Dns { get; set; }

        public TimeSpan? Connect { get; set; }

        public TimeSpan? Tunnel { get; set; }

        public TimeSpan? Tls { get; set; }

        public TimeSpan? Send { get; set; }

        public long? SentAt { get; set; }

        public long? FirstByteAt { get; set; }

        public TimeSpan Since(long timestamp) => time.GetElapsedTime(timestamp);

        public PhaseTimings Finish()
        {
            var end = time.GetTimestamp();
            TimeSpan? wait = SentAt is long sent && FirstByteAt is long first ? time.GetElapsedTime(sent, first) : null;
            TimeSpan? download = FirstByteAt is long f && wait is not null ? time.GetElapsedTime(f, end) : null;
            return new PhaseTimings(Dns, Connect, Tls, Send, wait, download, time.GetElapsedTime(Start, end)) { Tunnel = Tunnel };
        }
    }

    private async Task<Hop> SendOneAsync(RequestSpec request, RequestUrl url, SendOptions options, CancellationToken token)
    {
        var clock = new Clock(time);
        ReadOnlyMemory<byte> head = ReadOnlyMemory<byte>.Empty;
        string? remote = null;
        var phase = "before connecting";
        ProxyServer? proxy = null;
        ProxyTunnel? tunnel = null;
        var sent = request;

        Hop Fail(HopOutcome outcome, string? error) =>
            new(outcome, new Exchange(sent, head, null, clock.Finish(), remote) { Proxy = proxy, Tunnel = tunnel }, error, phase);

        if (options.Proxy is { } proxies && !proxies.TryChoose(url, out proxy, out var proxyError))
        {
            return Fail(HopOutcome.InvalidRequest, proxyError);
        }

        // Through a proxy, an http:// request goes to the proxy in absolute form, with the proxy's
        // credentials; an https:// one goes inside a CONNECT tunnel, where the proxy sees only the
        // tunnel and its credentials never reach the server (decision 56).
        var absoluteForm = proxy is not null && !url.IsHttps;
        if (absoluteForm && proxy!.Authorization is { } proxyAuthorization)
        {
            sent = WithProxyAuthorization(request, proxyAuthorization);
        }

        if (!RequestWriter.TryPrepare(sent, url, absoluteForm, out var prepared, out var invalid))
        {
            return Fail(HopOutcome.InvalidRequest, invalid);
        }

        var connectHost = proxy?.Host ?? url.Host;
        var connectPort = proxy?.Port ?? url.Port;
        var connectIsIpLiteral = proxy?.HostIsIpLiteral ?? url.HostIsIpLiteral;

        Socket? socket = null;
        Stream? stream = null;
        // Disposing the socket is what makes a pending connect, handshake, or read return at once
        // when the token fires, whatever the platform's support for cancelling that operation.
        using var abort = token.Register(() => socket?.Dispose());
        try
        {
            phase = proxy is null ? "resolving the host name" : "resolving the proxy's host name";
            IReadOnlyList<IPAddress> addresses;
            if (connectIsIpLiteral)
            {
                addresses = [IPAddress.Parse(connectHost)];
            }
            else
            {
                var dnsStart = time.GetTimestamp();
                // WaitAsync: a resolver that ignores the token must not hold up cancellation.
                var resolution = await resolver.ResolveAsync(connectHost, token).WaitAsync(token).ConfigureAwait(false);
                clock.Dns = clock.Since(dnsStart);
                if (resolution.Addresses.Count == 0)
                {
                    return Fail(
                        HopOutcome.DnsFailed,
                        proxy is null
                            ? $"Couldn't resolve the host '{url.Host}' ({resolution.FailureReason}). Check the spelling, and your DNS or VPN connection."
                            : $"Couldn't resolve the proxy's host '{proxy.Host}' ({resolution.FailureReason}). Check the proxy's address in {proxy.SettingName}, and your DNS or VPN connection.");
                }

                addresses = resolution.Addresses;
            }

            phase = proxy is null ? "connecting" : "connecting to the proxy";
            var connectStart = time.GetTimestamp();
            SocketException? lastRefusal = null;
            foreach (var address in addresses)
            {
                token.ThrowIfCancellationRequested();
                Socket? attempt = null;
                try
                {
                    // Created inside the try: on a machine without IPv6, creating the socket is
                    // what fails, and the next address should still be tried.
                    attempt = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    socket = attempt;
                    await attempt.ConnectAsync(new IPEndPoint(address, connectPort), token).ConfigureAwait(false);
                    remote = FormatEndPoint(address, connectPort);
                    break;
                }
                catch (SocketException e) when (!token.IsCancellationRequested)
                {
                    lastRefusal = e;
                    attempt?.Dispose();
                    socket = null;
                }
            }

            if (socket is null)
            {
                var reason = lastRefusal?.Message ?? "no address to try";
                return Fail(
                    HopOutcome.ConnectFailed,
                    proxy is null
                        ? $"Couldn't connect to {url.Authority} ({reason}). Check the server is running and the port is right."
                        : $"Couldn't connect to the proxy {proxy.Authority} ({reason}). Check the proxy is running, and its address and port in {proxy.SettingName}."
                            + (proxy.PortIsDefault ? $" No port was given, so inu used {ProxyServer.DefaultPort}, curl's default for a proxy." : ""));
            }

            clock.Connect = clock.Since(connectStart);
            stream = new NetworkStream(socket, ownsSocket: true);

            if (proxy is not null && url.IsHttps)
            {
                phase = "opening a tunnel through the proxy";
                var tunnelStart = time.GetTimestamp();
                tunnel = ProxyConnect.Request(url, sent, proxy);
                await stream.WriteAsync(tunnel.RequestHead, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);

                var proxyReader = new ResponseReader(stream, time, spill);
                ReceivedResponse answer;
                try
                {
                    answer = await proxyReader.ReadAsync("CONNECT", token).ConfigureAwait(false);
                }
                catch (MalformedResponseException e)
                {
                    return Fail(HopOutcome.ProtocolError, $"The proxy {proxy.Authority} didn't answer the CONNECT for {tunnel.Target} as an HTTP proxy would. {e.Message}");
                }
                catch (ResponseTruncatedException)
                {
                    return Fail(HopOutcome.ConnectionLost, $"The proxy {proxy.Authority} closed the connection before answering the CONNECT for {tunnel.Target}. Check its logs, and that {proxy.SettingName} names an HTTP proxy.");
                }

                tunnel = tunnel with { Response = answer };
                clock.Tunnel = clock.Since(tunnelStart);
                if (answer.StatusCode is < 200 or >= 300)
                {
                    return Fail(HopOutcome.TunnelFailed, ProxyConnect.Refusal(proxy, tunnel.Target, url, answer));
                }

                if (proxyReader.HasBufferedBytes)
                {
                    return Fail(HopOutcome.ProtocolError, $"The proxy {proxy.Authority} sent more after accepting the tunnel to {tunnel.Target}, before the TLS handshake began. It may not be an HTTP proxy.");
                }
            }

            if (url.IsHttps)
            {
                phase = "in the TLS handshake";
                var tlsStart = time.GetTimestamp();
                var (tls, tlsError) = await AuthenticateAsync(stream, url, options, token).ConfigureAwait(false);
                if (tls is null)
                {
                    return Fail(HopOutcome.TlsFailed, tlsError);
                }

                stream = tls;
                clock.Tls = clock.Since(tlsStart);
            }

            phase = "sending the request";
            head = prepared.Head;
            var sendStart = time.GetTimestamp();
            await WriteRequestAsync(stream, prepared, token).ConfigureAwait(false);
            clock.Send = clock.Since(sendStart);
            clock.SentAt = time.GetTimestamp();

            phase = "waiting for the response";
            var reader = new ResponseReader(stream, time, spill);
            try
            {
                var received = await reader.ReadAsync(sent.Method, token).ConfigureAwait(false);
                phase = "decoding the body";
                try
                {
                    received = await ContentDecoder.DecodeAsync(received, options.DecodeContent, spill, token).ConfigureAwait(false);
                }
                catch
                {
                    // Cancelled or out of disk part way: no exchange will own this body, so it goes now.
                    received.Body.Dispose();
                    throw;
                }

                clock.FirstByteAt = reader.FirstByteTimestamp;
                var exchange = new Exchange(sent, head, received, clock.Finish(), remote) { Proxy = proxy, Tunnel = tunnel };
                return new Hop(HopOutcome.Completed, exchange, null, phase);
            }
            finally
            {
                clock.FirstByteAt ??= reader.FirstByteTimestamp;
                if (reader.FirstByteTimestamp is not null && phase == "waiting for the response")
                {
                    phase = "reading the response";
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            return Fail(HopOutcome.Aborted, null);
        }
        catch (MalformedResponseException e)
        {
            return Fail(HopOutcome.ProtocolError, e.Message);
        }
        catch (ResponseTruncatedException e)
        {
            return Fail(HopOutcome.ConnectionLost, e.Message);
        }
        catch (SpillFailedException e)
        {
            return Fail(HopOutcome.TempFileFailed, e.Message);
        }
        catch (IOException e)
        {
            return Fail(HopOutcome.ConnectionLost, LostMessage(phase, proxy, e.Message));
        }
        catch (SocketException e)
        {
            return Fail(HopOutcome.ConnectionLost, LostMessage(phase, proxy, e.Message));
        }
        finally
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            socket?.Dispose();
        }
    }

    private static string LostMessage(string phase, ProxyServer? proxy, string reason) =>
        proxy is null
            ? $"The connection failed while {phase} ({reason}). Try again; if it keeps happening, check the server's logs."
            : $"The connection through the proxy {proxy.Authority} failed while {phase} ({reason}). Try again; if it keeps happening, check the proxy's and the server's logs.";

    /// <summary>
    /// The request with the proxy's <c>Proxy-Authorization</c> after <c>Host</c>, where curl puts it,
    /// unless the user gave that header themselves (theirs is sent instead, as in curl).
    /// </summary>
    private static RequestSpec WithProxyAuthorization(RequestSpec request, string value)
    {
        if (request.Headers.Any(h => h.Name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)))
        {
            return request;
        }

        var headers = request.Headers.ToList();
        var host = headers.FindIndex(h => h.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
        headers.Insert(host + 1, new HttpHeader("Proxy-Authorization", value));
        return request with { Headers = headers };
    }

    private static async Task<(SslStream? Stream, string? Error)> AuthenticateAsync(
        Stream stream,
        RequestUrl url,
        SendOptions options,
        CancellationToken token)
    {
        var problems = SslPolicyErrors.None;
        X509ChainStatusFlags chainStatus = X509ChainStatusFlags.NoError;
        var tls = new SslStream(stream, leaveInnerStreamOpen: true);
        var settings = new SslClientAuthenticationOptions
        {
            TargetHost = url.Host,
            // HTTP/1.1 only: the engine writes HTTP/1.1 bytes, and HTTP/2 would lowercase every header name.
            ApplicationProtocols = [SslApplicationProtocol.Http11],
            RemoteCertificateValidationCallback = (_, _, chain, errors) =>
            {
                problems = errors;
                foreach (var status in chain?.ChainStatus ?? [])
                {
                    chainStatus |= status.Status;
                }

                return errors == SslPolicyErrors.None || options.AllowInvalidCertificates;
            },
        };

        try
        {
            await tls.AuthenticateAsClientAsync(settings, token).ConfigureAwait(false);
            return (tls, null);
        }
        catch (AuthenticationException e) when (!token.IsCancellationRequested)
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            if (problems != SslPolicyErrors.None)
            {
                return (null, $"The server's TLS certificate for '{url.Host}' isn't trusted ({DescribeCertificateProblem(problems, chainStatus)}). "
                    + "If you trust this server, allow invalid certificates for this request (-k in the CLI).");
            }

            return (null, $"The TLS handshake with {url.Authority} failed ({e.Message}). Check the server speaks TLS on this port.");
        }
        catch (IOException e) when (!token.IsCancellationRequested)
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            return (null, $"The TLS handshake with {url.Authority} failed ({e.Message}). Check the server speaks TLS on this port, or use http://.");
        }
    }

    private static string DescribeCertificateProblem(SslPolicyErrors problems, X509ChainStatusFlags chainStatus)
    {
        var parts = new List<string>();
        if (problems.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            parts.Add("it is for a different host name");
        }

        if (problems.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            parts.Add("the server sent no certificate");
        }

        if (problems.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            parts.Add(chainStatus == X509ChainStatusFlags.NoError ? "its chain didn't validate" : $"chain: {chainStatus}");
        }

        return string.Join("; ", parts);
    }

    private static async Task WriteRequestAsync(Stream stream, RequestWriter.Prepared prepared, CancellationToken token)
    {
        var body = prepared.Body;
        if (!prepared.ChunkedBody)
        {
            // One write for a small request, so the head and body leave in as few packets as possible.
            if (body.Length <= 64 * 1024)
            {
                var whole = new byte[prepared.Head.Length + body.Length];
                prepared.Head.CopyTo(whole, 0);
                body.CopyTo(whole.AsMemory(prepared.Head.Length));
                await stream.WriteAsync(whole, token).ConfigureAwait(false);
            }
            else
            {
                await stream.WriteAsync(prepared.Head, token).ConfigureAwait(false);
                await stream.WriteAsync(body, token).ConfigureAwait(false);
            }
        }
        else
        {
            await stream.WriteAsync(prepared.Head, token).ConfigureAwait(false);
            if (!body.IsEmpty)
            {
                var size = System.Text.Encoding.ASCII.GetBytes($"{body.Length:X}\r\n");
                await stream.WriteAsync(size, token).ConfigureAwait(false);
                await stream.WriteAsync(body, token).ConfigureAwait(false);
                await stream.WriteAsync("\r\n"u8.ToArray(), token).ConfigureAwait(false);
            }

            await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), token).ConfigureAwait(false);
        }

        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string FormatEndPoint(IPAddress address, int port) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]:{port}" : $"{address}:{port}";
}
