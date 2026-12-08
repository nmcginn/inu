using System.Globalization;
using System.Text;
using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>
/// What <c>inu send</c> writes to stderr about the exchange when asked (PLAN §4.3; by default,
/// nothing, as with curl, decision 40): every hop's status and headers with <c>-i</c>, and with
/// <c>-v</c> the request head exactly as written to the connection, the response head, sizes, and
/// timing. Never the body.
/// </summary>
internal static class Trace
{
    public static string StatusLine(ReceivedResponse response) =>
        response.ReasonPhrase.Length == 0
            ? $"{response.HttpVersion} {response.StatusCode.ToString(CultureInfo.InvariantCulture)}"
            : $"{response.HttpVersion} {response.StatusCode.ToString(CultureInfo.InvariantCulture)} {response.ReasonPhrase}";

    /// <summary>
    /// <c>-i</c>: each hop's status line and headers, then a blank line, as curl prints them, with a
    /// proxy's answer to <c>CONNECT</c> first, as curl's <c>-i</c> shows it too.
    /// </summary>
    public static string Include(SendResult result)
    {
        var text = new StringBuilder();
        foreach (var exchange in result.Exchanges)
        {
            foreach (var response in new[] { exchange.Tunnel?.Response, exchange.Response }.OfType<ReceivedResponse>())
            {
                text.Append(StatusLine(response)).Append('\n');
                foreach (var header in response.Headers)
                {
                    text.Append(header.Name).Append(": ").Append(header.Value).Append('\n');
                }

                text.Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// <c>-v</c>: curl's <c>&gt;</c>/<c>&lt;</c>/<c>*</c> shape. Outgoing headers are printed in
    /// full, secrets included; that is what <c>-v</c> is for, and the one exception to never
    /// printing them (CLAUDE.md).
    /// </summary>
    public static string Verbose(SendResult result)
    {
        var text = new StringBuilder();
        foreach (var exchange in result.Exchanges)
        {
            if (exchange.Proxy is { } proxy)
            {
                text.Append("* Using the proxy ").Append(proxy.Authority).Append(" from ").Append(proxy.SettingName)
                    .Append(exchange.Tunnel is null ? ", sending the request to it in absolute form\n" : ", through a CONNECT tunnel\n");
            }

            if (exchange.RemoteAddress is { } address)
            {
                text.Append("* Connected to ").Append(address).Append('\n');
            }

            if (exchange.Tunnel is { } tunnel)
            {
                AppendHead(text, tunnel.RequestHead);
                if (tunnel.Response is { } answer)
                {
                    text.Append("< ").Append(StatusLine(answer)).Append('\n');
                    AppendHeaders(text, answer.Headers);
                    text.Append("<\n");
                    if (answer.StatusCode is >= 200 and < 300)
                    {
                        text.Append("* Tunnel open to ").Append(tunnel.Target).Append('\n');
                    }
                    else if (!answer.Body.IsEmpty)
                    {
                        text.Append("* The proxy's answer had ").Append(Bytes(answer.Body.Length)).Append(" of body, not printed\n");
                    }
                }
            }

            if (!exchange.RequestHead.IsEmpty)
            {
                AppendHead(text, exchange.RequestHead);

                if (!exchange.Request.Body.IsEmpty)
                {
                    text.Append("* Sent ").Append(Bytes(exchange.Request.Body.Length)).Append(" of body\n");
                }
            }

            if (exchange.Response is { } response)
            {
                foreach (var interim in response.Interim)
                {
                    text.Append("< ").Append(response.HttpVersion).Append(' ')
                        .Append(interim.StatusCode.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(interim.ReasonPhrase).Append('\n');
                    AppendHeaders(text, interim.Headers);
                    text.Append("<\n");
                }

                text.Append("< ").Append(StatusLine(response)).Append('\n');
                AppendHeaders(text, response.Headers);
                text.Append("<\n");
                text.Append("* Received ").Append(Bytes(response.DecodedSizeBytes)).Append(" of body");
                if (response.Decoding == ContentDecoding.Decoded)
                {
                    text.Append(", decoded from ").Append(Bytes(response.EncodedSizeBytes)).Append(" on the wire");
                }

                text.Append('\n');
                foreach (var trailer in response.Trailers)
                {
                    text.Append("< ").Append(trailer.Name).Append(": ").Append(trailer.Value).Append(" (trailer)\n");
                }
            }

            text.Append("* Timing: ").Append(Timing(exchange.Timings)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A request head exactly as written to the connection, one <c>&gt;</c> line per line.</summary>
    private static void AppendHead(StringBuilder text, ReadOnlyMemory<byte> requestHead)
    {
        var head = Encoding.UTF8.GetString(requestHead.Span);
        foreach (var line in head.Split("\r\n").SkipLast(1))
        {
            text.Append(line.Length == 0 ? ">" : "> " + line).Append('\n');
        }
    }

    private static void AppendHeaders(StringBuilder text, IReadOnlyList<HttpHeader> headers)
    {
        foreach (var header in headers)
        {
            text.Append("< ").Append(header.Name).Append(": ").Append(header.Value).Append('\n');
        }
    }

    private static string Timing(PhaseTimings t)
    {
        var parts = new List<string>();

        void Add(string name, TimeSpan? value)
        {
            if (value is { } v)
            {
                parts.Add($"{name} {Ms(v)}");
            }
        }

        Add("dns", t.Dns);
        Add("connect", t.Connect);
        Add("tunnel", t.Tunnel);
        Add("tls", t.Tls);
        Add("send", t.Send);
        Add("wait", t.Wait);
        Add("download", t.Download);
        Add("total", t.Total);
        return string.Join(", ", parts);
    }

    private static string Ms(TimeSpan value) => value.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    private static string Bytes(long count) =>
        count == 1 ? "1 byte" : count.ToString("N0", CultureInfo.InvariantCulture) + " bytes";
}
