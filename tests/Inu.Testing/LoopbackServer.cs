using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Inu.Testing;

/// <summary>
/// The in-process Kestrel server every engine and CLI test sends to (decision 15). It listens on
/// loopback only: plain HTTP on 127.0.0.1, HTTPS with a fresh self-signed certificate, and HTTP on
/// [::1] when the machine has IPv6.
///
/// <para><c>/echo</c> answers with the raw bytes of the request exactly as they arrived on the
/// connection, captured below Kestrel's parser, so tests can assert header case, order,
/// duplicates, and bodies byte for byte. Tests add their own endpoints with <see cref="Route"/>.</para>
/// </summary>
public sealed class LoopbackServer : IAsyncDisposable
{
    private const string CaptureKey = "inu.raw-request";

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, RequestDelegate> _routes = new(StringComparer.Ordinal);

    private LoopbackServer(WebApplication app, X509Certificate2 certificate)
    {
        _app = app;
        Certificate = certificate;
    }

    public int HttpPort { get; private set; }

    public int HttpsPort { get; private set; }

    /// <summary>The [::1] port, or <c>null</c> when the machine has no IPv6 loopback.</summary>
    public int? Ipv6Port { get; private set; }

    public X509Certificate2 Certificate { get; }

    /// <summary>True when the OS can bind [::1]. Some containers can't.</summary>
    public static bool HasIpv6Loopback
    {
        get
        {
            try
            {
                using var probe = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
                probe.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }

    public static async Task<LoopbackServer> StartAsync()
    {
        var certificate = TestCertificate.CreateSelfSigned();
        var withIpv6 = HasIpv6Loopback;

        // The empty builder reads no configuration: no environment variables, appsettings.json, or
        // command line. Any other builder adds whatever Kestrel endpoints the machine's environment
        // names (Kestrel__Endpoints__Http__Url, set for some other service) to the ones below, and
        // then every test project's server binds the same fixed port and all but one fail to start.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = null;
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Use(CaptureRawBytes));
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.UseHttps(certificate);
                listen.Use(CaptureRawBytes);
            });
            if (withIpv6)
            {
                kestrel.Listen(IPAddress.IPv6Loopback, 0, listen => listen.Use(CaptureRawBytes));
            }
        });

        var app = builder.Build();
        var server = new LoopbackServer(app, certificate);
        app.Run(server.HandleAsync);
        await app.StartAsync().ConfigureAwait(false);

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        foreach (var address in addresses.Select(a => new Uri(a)))
        {
            if (address.Scheme == "https")
            {
                server.HttpsPort = address.Port;
            }
            else if (address.Host.StartsWith('['))
            {
                server.Ipv6Port = address.Port;
            }
            else
            {
                server.HttpPort = address.Port;
            }
        }

        return server;
    }

    /// <summary><c>http://127.0.0.1:port</c> + <paramref name="pathAndQuery"/>.</summary>
    public string Url(string pathAndQuery) => $"http://127.0.0.1:{HttpPort}{pathAndQuery}";

    /// <summary><c>https://localhost:port</c> + <paramref name="pathAndQuery"/>; resolve localhost with a fake resolver.</summary>
    public string HttpsUrl(string pathAndQuery) => $"https://localhost:{HttpsPort}{pathAndQuery}";

    /// <summary>Serves <paramref name="handler"/> at exactly <paramref name="path"/> (no query), for any method.</summary>
    public void Route(string path, RequestDelegate handler) => _routes[path] = handler;

    /// <summary>Serves fixed bytes with the given headers at <paramref name="path"/>.</summary>
    public void RouteBytes(string path, byte[] body, params (string Name, string Value)[] headers) =>
        Route(path, async context =>
        {
            foreach (var (name, value) in headers)
            {
                context.Response.Headers.Append(name, value);
            }

            context.Response.ContentLength = body.Length;
            await context.Response.Body.WriteAsync(body, context.RequestAborted).ConfigureAwait(false);
        });

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        Certificate.Dispose();
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        if (_routes.TryGetValue(path, out var route))
        {
            await route(context).ConfigureAwait(false);
            return;
        }

        // Any path under /echo too, so a request's path parameters can be seen filled in.
        if (path == "/echo" || path.StartsWith("/echo/", StringComparison.Ordinal))
        {
            await EchoAsync(context).ConfigureAwait(false);
            return;
        }

        if (path.StartsWith("/status/", StringComparison.Ordinal) && int.TryParse(path["/status/".Length..], out var status))
        {
            context.Response.StatusCode = status;
            return;
        }

        if (path == "/never")
        {
            // Accepts the request and never answers, until the client goes away.
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
            return;
        }

        if (path == "/loop")
        {
            context.Response.StatusCode = 302;
            context.Response.Headers.Location = "/loop";
            return;
        }

        if (path.StartsWith("/redirect/", StringComparison.Ordinal))
        {
            // /redirect/<status>/<hops-left>: hops-left more redirects with <status>, then /echo.
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var code = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            var left = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            context.Response.StatusCode = code;
            context.Response.Headers.Location = left <= 1 ? "/echo" : $"/redirect/{code}/{left - 1}";
            return;
        }

        context.Response.StatusCode = 404;
    }

    /// <summary>
    /// The request's bytes exactly as they arrived, its body read to the end first, for a route of a
    /// test's own that asserts on them as <c>/echo</c> does.
    /// </summary>
    public static async Task<byte[]> RawRequestAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted).ConfigureAwait(false);
        var capture = (RawCapture)context.Features.Get<IConnectionItemsFeature>()!.Items[CaptureKey]!;
        return capture.ToArray();
    }

    /// <summary>Answers with the request's bytes exactly as they arrived.</summary>
    private static async Task EchoAsync(HttpContext context)
    {
        // Read the body to the end first, so the capture holds the whole request.
        var raw = await RawRequestAsync(context).ConfigureAwait(false);
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength = raw.Length;
        await context.Response.Body.WriteAsync(raw, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// Connection middleware that copies every byte the client sends before Kestrel parses it.
    /// Kestrel's parsed headers can't be used for this: it stores known headers by canonical
    /// name and enumerates them in its own order.
    /// </summary>
    private static ConnectionDelegate CaptureRawBytes(ConnectionDelegate next) => async connection =>
    {
        var original = connection.Transport;
        var capture = new RawCapture();
        connection.Items[CaptureKey] = capture;

        var tee = new Pipe();
        var pump = PumpAsync(original.Input, tee.Writer, capture);
        connection.Transport = new DuplexPipe(tee.Reader, original.Output);
        try
        {
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            original.Input.CancelPendingRead();
            await pump.ConfigureAwait(false);
            connection.Transport = original;
        }
    };

    private static async Task PumpAsync(PipeReader source, PipeWriter destination, RawCapture capture)
    {
        try
        {
            while (true)
            {
                var result = await source.ReadAsync().ConfigureAwait(false);
                foreach (var segment in result.Buffer)
                {
                    capture.Append(segment.Span);
                    await destination.WriteAsync(segment).ConfigureAwait(false);
                }

                source.AdvanceTo(result.Buffer.End);
                if (result.IsCompleted || result.IsCanceled)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ConnectionResetException or OperationCanceledException or InvalidOperationException)
        {
            // The client went away; the capture holds whatever arrived.
        }
        finally
        {
            await destination.CompleteAsync().ConfigureAwait(false);
        }
    }

    private sealed class DuplexPipe(PipeReader input, PipeWriter output) : IDuplexPipe
    {
        public PipeReader Input { get; } = input;

        public PipeWriter Output { get; } = output;
    }

    private sealed class RawCapture
    {
        private readonly List<byte> _bytes = [];

        public void Append(ReadOnlySpan<byte> bytes)
        {
            lock (_bytes)
            {
                _bytes.AddRange(bytes);
            }
        }

        public byte[] ToArray()
        {
            lock (_bytes)
            {
                return [.. _bytes];
            }
        }
    }
}
