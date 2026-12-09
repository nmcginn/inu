using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using Inu.Core.Http;

namespace Inu.Core.History;

/// <summary>
/// A body as it will be stored: where its bytes are, how many of them are kept (the first
/// <paramref name="StoredSizeBytes"/>), their hash, and what was cut.
/// </summary>
internal sealed record PreparedBody(string Hash, MessageBody Source, long StoredSizeBytes, long OriginalSizeBytes, bool Truncated);

/// <summary>The prepared body for each request body (bytes in memory) and each response body, found by the body itself.</summary>
internal sealed class PreparedBodies
{
    // Keyed by the memory itself, so a request body repeated across redirect hops is hashed once.
    public Dictionary<ReadOnlyMemory<byte>, PreparedBody> Requests { get; } = [];

    public Dictionary<MessageBody, PreparedBody> Responses { get; } = new(ReferenceEqualityComparer.Instance);

    public IEnumerable<PreparedBody> All => Requests.Values.Concat(Responses.Values);

    public PreparedBody? For(ReadOnlyMemory<byte> body) => body.IsEmpty ? null : Requests[body];

    public PreparedBody? For(MessageBody body) => body.IsEmpty ? null : Responses[body];
}

/// <summary>
/// The <c>detail</c> column: one JSON object holding the options, the request, and every hop,
/// written with <see cref="Utf8JsonWriter"/> and read with <see cref="JsonDocument"/> so nothing
/// needs reflection (decision 49). Every header is stored with its value as sent, sensitive ones
/// included (decision 51). Bodies appear as a hash into <c>blobs</c>.
/// </summary>
internal static class HistoryDetail
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Write(HistoryRecord record, PreparedBodies body)
    {
        var buffer = new ArrayBufferWriter<byte>(2048);
        using (var json = new Utf8JsonWriter(buffer, WriterOptions))
        {
            json.WriteStartObject();
            WriteOptions(json, record.Options);
            json.WritePropertyName("request");
            WriteRequest(json, record.Request, body);
            json.WriteStartArray("exchanges");
            foreach (var exchange in record.Result.Exchanges)
            {
                json.WriteStartObject();
                json.WritePropertyName("request");
                WriteRequest(json, exchange.Request, body);
                json.WriteString("remoteAddress", exchange.RemoteAddress);
                WriteProxy(json, exchange, body);
                if (exchange.Response is { } response)
                {
                    json.WritePropertyName("response");
                    WriteResponse(json, response, body);
                }
                else
                {
                    json.WriteNull("response");
                }

                WriteTimings(json, exchange.Timings);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// The proxy and tunnel, only for a hop that used one, so a direct hop's record is unchanged and
    /// entries written before decision 56 read the same way.
    /// </summary>
    private static void WriteProxy(Utf8JsonWriter json, Exchange exchange, PreparedBodies body)
    {
        if (exchange.Proxy is { } proxy)
        {
            json.WriteStartObject("proxy");
            json.WriteString("authority", proxy.Authority);
            json.WriteString("settingName", proxy.SettingName);
            json.WriteEndObject();
        }

        if (exchange.Tunnel is { } tunnel)
        {
            json.WriteStartObject("tunnel");
            json.WriteString("target", tunnel.Target);
            WriteHeaders(json, "headers", tunnel.Headers);
            if (tunnel.Response is { } answer)
            {
                json.WritePropertyName("response");
                WriteResponse(json, answer, body);
            }
            else
            {
                json.WriteNull("response");
            }

            json.WriteEndObject();
        }
    }

    private static void WriteOptions(Utf8JsonWriter json, SendOptions options)
    {
        json.WriteStartObject("options");
        json.WriteBoolean("followRedirects", options.FollowRedirects);
        json.WriteNumber("maxRedirects", options.MaxRedirects);
        json.WriteBoolean("keepMethodOnRedirect", options.KeepMethodOnRedirect);
        if (options.TimeoutMs is { } timeout)
        {
            json.WriteNumber("timeoutMs", timeout);
        }
        else
        {
            json.WriteNull("timeoutMs");
        }

        json.WriteBoolean("allowInvalidCertificates", options.AllowInvalidCertificates);
        json.WriteBoolean("decodeContent", options.DecodeContent);
        if (options.Proxy?.DirectBy is { } directBy)
        {
            // Only when a setting turned proxies off (decision 100), so every other record is unchanged.
            json.WriteString("proxyOff", directBy);
        }

        json.WriteStartArray("defaultHeaderNames");
        foreach (var name in options.DefaultHeaderNames.Order(StringComparer.Ordinal))
        {
            json.WriteStringValue(name);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteRequest(Utf8JsonWriter json, RequestSpec request, PreparedBodies body)
    {
        json.WriteStartObject();
        json.WriteString("method", request.Method);
        json.WriteString("url", request.Url);
        json.WriteStartArray("headers");
        foreach (var header in request.Headers)
        {
            json.WriteStartObject();
            json.WriteString("name", header.Name);
            if (header.Separator != HttpHeader.DefaultSeparator)
            {
                json.WriteString("separator", header.Separator);
            }

            json.WriteString("value", header.Value);

            json.WriteEndObject();
        }

        json.WriteEndArray();
        WriteBody(json, body.For(request.Body));
        json.WriteEndObject();
    }

    private static void WriteResponse(Utf8JsonWriter json, ReceivedResponse response, PreparedBodies body)
    {
        json.WriteStartObject();
        json.WriteString("httpVersion", response.HttpVersion);
        json.WriteNumber("statusCode", response.StatusCode);
        json.WriteString("reasonPhrase", response.ReasonPhrase);
        WriteHeaders(json, "headers", response.Headers);
        WriteHeaders(json, "trailers", response.Trailers);
        json.WriteStartArray("interim");
        foreach (var interim in response.Interim)
        {
            json.WriteStartObject();
            json.WriteNumber("statusCode", interim.StatusCode);
            json.WriteString("reasonPhrase", interim.ReasonPhrase);
            WriteHeaders(json, "headers", interim.Headers);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        WriteBody(json, body.For(response.Body));
        json.WriteNumber("encodedSizeBytes", response.EncodedSizeBytes);
        json.WriteString("decoding", HistoryNames.Of(response.Decoding));
        json.WriteString("decodingNote", response.DecodingNote);
        json.WriteEndObject();
    }

    private static void WriteHeaders(Utf8JsonWriter json, string property, IReadOnlyList<HttpHeader> headers)
    {
        json.WriteStartArray(property);
        foreach (var header in headers)
        {
            json.WriteStartObject();
            json.WriteString("name", header.Name);
            json.WriteString("value", header.Value);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void WriteBody(Utf8JsonWriter json, PreparedBody? body)
    {
        if (body is null)
        {
            json.WriteNull("body");
            return;
        }

        json.WriteStartObject("body");
        json.WriteString("hash", body.Hash);
        json.WriteNumber("storedSizeBytes", body.StoredSizeBytes);
        json.WriteNumber("originalSizeBytes", body.OriginalSizeBytes);
        json.WriteBoolean("truncated", body.Truncated);
        json.WriteEndObject();
    }

    private static void WriteTimings(Utf8JsonWriter json, PhaseTimings timings)
    {
        // Ticks, so a timing reads back exactly as measured.
        json.WriteStartObject("timingTicks");
        WriteTicks(json, "dns", timings.Dns);
        WriteTicks(json, "connect", timings.Connect);
        if (timings.Tunnel is { } tunnel)
        {
            WriteTicks(json, "tunnel", tunnel);
        }

        WriteTicks(json, "tls", timings.Tls);
        WriteTicks(json, "send", timings.Send);
        WriteTicks(json, "wait", timings.Wait);
        WriteTicks(json, "download", timings.Download);
        WriteTicks(json, "total", timings.Total);
        json.WriteEndObject();
    }

    private static void WriteTicks(Utf8JsonWriter json, string property, TimeSpan? value)
    {
        if (value is { } v)
        {
            json.WriteNumber(property, v.Ticks);
        }
        else
        {
            json.WriteNull(property);
        }
    }

    /// <summary>The hashes of every body <paramref name="detail"/> refers to.</summary>
    public static IEnumerable<string> BodyHashes(JsonElement detail)
    {
        foreach (var request in Requests(detail))
        {
            if (request.GetProperty("body") is { ValueKind: JsonValueKind.Object } body)
            {
                yield return body.GetProperty("hash").GetString()!;
            }
        }

        foreach (var exchange in detail.GetProperty("exchanges").EnumerateArray())
        {
            if (exchange.GetProperty("response") is { ValueKind: JsonValueKind.Object } response
                && response.GetProperty("body") is { ValueKind: JsonValueKind.Object } body)
            {
                yield return body.GetProperty("hash").GetString()!;
            }

            if (exchange.TryGetProperty("tunnel", out var tunnel)
                && tunnel.GetProperty("response") is { ValueKind: JsonValueKind.Object } answer
                && answer.GetProperty("body") is { ValueKind: JsonValueKind.Object } answerBody)
            {
                yield return answerBody.GetProperty("hash").GetString()!;
            }
        }
    }

    private static IEnumerable<JsonElement> Requests(JsonElement detail) =>
        detail.GetProperty("exchanges").EnumerateArray().Select(e => e.GetProperty("request")).Prepend(detail.GetProperty("request"));

    /// <summary>Reads what <see cref="Write"/> wrote, with bodies looked up by the caller.</summary>
    /// <param name="body">The stored body for a hash, or <c>null</c> when it is gone.</param>
    public static (SendOptions Options, StoredRequest Request, IReadOnlyList<StoredExchange> Exchanges) Read(
        JsonElement detail, Func<string, MessageBody?> body)
    {
        var options = ReadOptions(detail.GetProperty("options"));
        var request = ReadRequest(detail.GetProperty("request"), body);
        var exchanges = detail.GetProperty("exchanges").EnumerateArray()
            .Select(e => new StoredExchange(
                ReadRequest(e.GetProperty("request"), body),
                e.GetProperty("response") is { ValueKind: JsonValueKind.Object } response ? ReadResponse(response, body) : null,
                ReadTimings(e.GetProperty("timingTicks")),
                e.GetProperty("remoteAddress").GetString())
            {
                Proxy = e.TryGetProperty("proxy", out var proxy)
                    ? new StoredProxy(proxy.GetProperty("authority").GetString()!, proxy.GetProperty("settingName").GetString()!)
                    : null,
                Tunnel = e.TryGetProperty("tunnel", out var tunnel)
                    ? new StoredTunnel(
                        tunnel.GetProperty("target").GetString()!,
                        ReadHeaders(tunnel.GetProperty("headers")),
                        tunnel.GetProperty("response") is { ValueKind: JsonValueKind.Object } answer ? ReadResponse(answer, body) : null)
                    : null,
            })
            .ToList();
        return (options, request, exchanges);
    }

    private static SendOptions ReadOptions(JsonElement options) => new()
    {
        FollowRedirects = options.GetProperty("followRedirects").GetBoolean(),
        MaxRedirects = options.GetProperty("maxRedirects").GetInt32(),
        KeepMethodOnRedirect = options.GetProperty("keepMethodOnRedirect").GetBoolean(),
        TimeoutMs = options.GetProperty("timeoutMs") is { ValueKind: JsonValueKind.Number } timeout ? timeout.GetInt32() : null,
        AllowInvalidCertificates = options.GetProperty("allowInvalidCertificates").GetBoolean(),
        DecodeContent = options.GetProperty("decodeContent").GetBoolean(),
        DefaultHeaderNames = options.GetProperty("defaultHeaderNames").EnumerateArray()
            .Select(n => n.GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase),
        Proxy = options.TryGetProperty("proxyOff", out var directBy) ? new ProxySettings { DirectBy = directBy.GetString() } : null,
    };

    private static StoredRequest ReadRequest(JsonElement request, Func<string, MessageBody?> body)
    {
        var headers = request.GetProperty("headers").EnumerateArray().Select(h => new HttpHeader(
            h.GetProperty("name").GetString()!,
            h.GetProperty("value").GetString()!)
        {
            Separator = h.TryGetProperty("separator", out var s) ? s.GetString()! : HttpHeader.DefaultSeparator,
        }).ToList();

        return new StoredRequest(
            request.GetProperty("method").GetString()!,
            request.GetProperty("url").GetString()!,
            headers,
            ReadBody(request.GetProperty("body"), body));
    }

    private static StoredResponse ReadResponse(JsonElement response, Func<string, MessageBody?> body) => new()
    {
        HttpVersion = response.GetProperty("httpVersion").GetString()!,
        StatusCode = response.GetProperty("statusCode").GetInt32(),
        ReasonPhrase = response.GetProperty("reasonPhrase").GetString()!,
        Headers = ReadHeaders(response.GetProperty("headers")),
        Trailers = ReadHeaders(response.GetProperty("trailers")),
        Interim = [.. response.GetProperty("interim").EnumerateArray().Select(i => new InterimResponse(
            i.GetProperty("statusCode").GetInt32(),
            i.GetProperty("reasonPhrase").GetString()!,
            ReadHeaders(i.GetProperty("headers"))))],
        Body = ReadBody(response.GetProperty("body"), body),
        EncodedSizeBytes = response.GetProperty("encodedSizeBytes").GetInt64(),
        Decoding = HistoryNames.Decoding(response.GetProperty("decoding").GetString()!),
        DecodingNote = response.GetProperty("decodingNote").GetString(),
    };

    private static List<HttpHeader> ReadHeaders(JsonElement headers) =>
        [.. headers.EnumerateArray().Select(h => new HttpHeader(h.GetProperty("name").GetString()!, h.GetProperty("value").GetString()!))];

    private static StoredBody ReadBody(JsonElement element, Func<string, MessageBody?> body)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return StoredBody.Empty;
        }

        var original = element.GetProperty("originalSizeBytes").GetInt64();
        var truncated = element.GetProperty("truncated").GetBoolean();
        return body(element.GetProperty("hash").GetString()!) is { } content
            ? new StoredBody(content, original, truncated, Missing: false)
            : new StoredBody(MessageBody.Empty, original, truncated, Missing: true);
    }

    private static PhaseTimings ReadTimings(JsonElement t)
    {
        static TimeSpan? Ticks(JsonElement e, string name) =>
            e.GetProperty(name) is { ValueKind: JsonValueKind.Number } n ? TimeSpan.FromTicks(n.GetInt64()) : null;

        return new PhaseTimings(Ticks(t, "dns"), Ticks(t, "connect"), Ticks(t, "tls"), Ticks(t, "send"), Ticks(t, "wait"), Ticks(t, "download"), Ticks(t, "total")!.Value)
        {
            Tunnel = t.TryGetProperty("tunnel", out _) ? Ticks(t, "tunnel") : null,
        };
    }
}
