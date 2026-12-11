using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using Inu.Core.Http;

namespace Inu.Cli.Send;

/// <summary>
/// Secrets beyond <see cref="SensitiveHeaders.Default"/> that <c>--json-result</c> leaves out: the
/// header or query parameter a collection request's API key auth adds (decision 131).
/// </summary>
internal sealed record ResultSecrets(IReadOnlyList<string> Headers, IReadOnlyList<string> QueryParameters)
{
    public static ResultSecrets None { get; } = new([], []);

    /// <summary>What <c>--json-result</c> writes in a URL in place of a secret query parameter's value.</summary>
    public const string RedactedValue = "<redacted>";
}

/// <summary>
/// <c>--json-result</c>: one JSON object describing the send (decisions 34 and 37). Written by hand with
/// <see cref="Utf8JsonWriter"/>, so no reflection and nothing to trim. The values of sensitive
/// request headers are left out and marked <c>"redacted": true</c>, and a secret query parameter's
/// value in a URL is written as <c>&lt;redacted&gt;</c>; only <c>-v</c> prints them.
/// </summary>
internal static class ResultJson
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        // Header values and URLs stay readable: this is stdout, not HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The object on one line, ending in a newline. <paramref name="historyId"/> is <c>null</c> when nothing was saved.</summary>
    public static byte[] Write(SendResult result, string? historyId) => Write(result, historyId, ResultSecrets.None);

    /// <summary>As <see cref="Write(SendResult, string?)"/>, leaving <paramref name="secrets"/> out too.</summary>
    public static byte[] Write(SendResult result, string? historyId, ResultSecrets secrets)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            json.WriteStartObject();
            json.WriteString("outcome", OutcomeName(result.Outcome));
            json.WriteString("error", result.ErrorMessage);
            json.WriteString("historyId", historyId);
            if (result.Response is { } final)
            {
                json.WriteNumber("statusCode", final.StatusCode);
            }
            else
            {
                json.WriteNull("statusCode");
            }

            json.WriteNumber("totalMs", Ms(result.Exchanges.Aggregate(TimeSpan.Zero, (sum, e) => sum + e.Timings.Total)));

            json.WriteStartArray("exchanges");
            foreach (var exchange in result.Exchanges)
            {
                WriteExchange(json, exchange, secrets);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteExchange(Utf8JsonWriter json, Exchange exchange, ResultSecrets secrets)
    {
        json.WriteStartObject();

        json.WriteStartObject("request");
        json.WriteString("method", exchange.Request.Method);
        json.WriteString("url", RedactQuery(exchange.Request.Url, secrets.QueryParameters));
        WriteHeaders(json, "headers", exchange.Request.Headers, redact: true, secrets.Headers);
        json.WriteNumber("bodySizeBytes", exchange.Request.Body.Length);
        json.WriteEndObject();

        json.WriteString("remoteAddress", exchange.RemoteAddress);

        // The proxy by address and the setting it came from; its credentials only ever appear as a
        // redacted Proxy-Authorization header (decision 56).
        if (exchange.Proxy is { } proxy)
        {
            json.WriteStartObject("proxy");
            json.WriteString("authority", proxy.Authority);
            json.WriteString("settingName", proxy.SettingName);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("proxy");
        }

        if (exchange.Tunnel is { } tunnel)
        {
            json.WriteStartObject("tunnel");
            json.WriteString("target", tunnel.Target);
            WriteHeaders(json, "headers", tunnel.Headers, redact: true);
            if (tunnel.Response is { } answer)
            {
                json.WriteStartObject("response");
                json.WriteString("httpVersion", answer.HttpVersion);
                json.WriteNumber("statusCode", answer.StatusCode);
                json.WriteString("reasonPhrase", answer.ReasonPhrase);
                WriteHeaders(json, "headers", answer.Headers, redact: false);
                json.WriteNumber("bodySizeBytes", answer.Body.Length);
                json.WriteEndObject();
            }
            else
            {
                json.WriteNull("response");
            }

            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("tunnel");
        }

        if (exchange.Response is { } response)
        {
            json.WriteStartObject("response");
            json.WriteString("httpVersion", response.HttpVersion);
            json.WriteNumber("statusCode", response.StatusCode);
            json.WriteString("reasonPhrase", response.ReasonPhrase);
            WriteHeaders(json, "headers", response.Headers, redact: false);
            if (response.Trailers.Count > 0)
            {
                WriteHeaders(json, "trailers", response.Trailers, redact: false);
            }

            json.WriteNumber("encodedSizeBytes", response.EncodedSizeBytes);
            json.WriteNumber("decodedSizeBytes", response.DecodedSizeBytes);
            json.WriteString("decoding", DecodingName(response.Decoding));
            json.WriteString("decodingNote", response.DecodingNote);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("response");
        }

        var t = exchange.Timings;
        json.WriteStartObject("timing");
        WriteMs(json, "dnsMs", t.Dns);
        WriteMs(json, "connectMs", t.Connect);
        WriteMs(json, "tunnelMs", t.Tunnel);
        WriteMs(json, "tlsMs", t.Tls);
        WriteMs(json, "sendMs", t.Send);
        WriteMs(json, "waitMs", t.Wait);
        WriteMs(json, "downloadMs", t.Download);
        WriteMs(json, "totalMs", t.Total);
        json.WriteEndObject();

        json.WriteEndObject();
    }

    /// <summary>The URL with the value of each query parameter named in <paramref name="names"/> (compared decoded) replaced.</summary>
    internal static string RedactQuery(string url, IReadOnlyList<string> names)
    {
        var question = url.IndexOf('?', StringComparison.Ordinal);
        if (names.Count == 0 || question < 0)
        {
            return url;
        }

        var fragment = url.IndexOf('#', question);
        var end = fragment < 0 ? url.Length : fragment;
        var segments = url[(question + 1)..end].Split('&');
        for (var i = 0; i < segments.Length; i++)
        {
            var equals = segments[i].IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? segments[i] : segments[i][..equals];
            if (names.Contains(Core.Collections.FormUrlEncoding.Decode(name)))
            {
                segments[i] = name + "=" + ResultSecrets.RedactedValue;
            }
        }

        return url[..(question + 1)] + string.Join('&', segments) + url[end..];
    }

    private static void WriteHeaders(Utf8JsonWriter json, string property, IReadOnlyList<HttpHeader> headers, bool redact, IReadOnlyList<string>? secretNames = null)
    {
        json.WriteStartArray(property);
        foreach (var header in headers)
        {
            json.WriteStartObject();
            json.WriteString("name", header.Name);
            if (redact && (SensitiveHeaders.Default.Contains(header.Name) || secretNames?.Contains(header.Name, StringComparer.OrdinalIgnoreCase) == true))
            {
                json.WriteBoolean("redacted", true);
            }
            else
            {
                json.WriteString("value", header.Value);
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteMs(Utf8JsonWriter json, string property, TimeSpan? value)
    {
        if (value is { } v)
        {
            json.WriteNumber(property, Ms(v));
        }
        else
        {
            json.WriteNull(property);
        }
    }

    private static double Ms(TimeSpan value) => Math.Round(value.TotalMilliseconds, 3);

    // Spelled out rather than derived from the enum names, so renaming a Core member can't change the format.
    public static string OutcomeName(SendOutcome outcome) => outcome switch
    {
        SendOutcome.Completed => "completed",
        SendOutcome.InvalidRequest => "invalidRequest",
        SendOutcome.DnsFailed => "dnsFailed",
        SendOutcome.ConnectFailed => "connectFailed",
        SendOutcome.TlsFailed => "tlsFailed",
        SendOutcome.TimedOut => "timedOut",
        SendOutcome.Cancelled => "cancelled",
        SendOutcome.ConnectionLost => "connectionLost",
        SendOutcome.ProtocolError => "protocolError",
        SendOutcome.RedirectStopped => "redirectStopped",
        SendOutcome.TunnelFailed => "tunnelFailed",
        SendOutcome.TempFileFailed => "tempFileFailed",
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}."),
    };

    private static string DecodingName(ContentDecoding decoding) => decoding switch
    {
        ContentDecoding.NotEncoded => "notEncoded",
        ContentDecoding.Decoded => "decoded",
        ContentDecoding.Skipped => "skipped",
        ContentDecoding.Unsupported => "unsupported",
        ContentDecoding.Failed => "failed",
        _ => throw new InvalidOperationException($"Unhandled decoding {decoding}."),
    };
}
