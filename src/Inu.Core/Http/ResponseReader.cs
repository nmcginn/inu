using System.Globalization;
using System.Text;

namespace Inu.Core.Http;

/// <summary>The server's bytes aren't a well-formed HTTP/1.x response. Internal: the engine turns it into a value.</summary>
internal sealed class MalformedResponseException(string message) : Exception(message);

/// <summary>The connection ended before the response was complete. Internal: the engine turns it into a value.</summary>
internal sealed class ResponseTruncatedException(string message) : Exception(message);

/// <summary>
/// Reads one HTTP/1.x response from a connection: status line, header lines exactly as sent, and
/// the body by whichever framing the response uses (RFC 9112 §6.3).
/// </summary>
/// <param name="spill">Where a body over the spill threshold goes; <c>null</c> keeps every body in memory (decision 69).</param>
internal sealed class ResponseReader(Stream stream, TimeProvider time, SpillSettings? spill = null)
{
    /// <summary>A generous cap on the status line plus headers, so a hostile server can't grow it without bound.</summary>
    private const int MaxHeadBytes = 1024 * 1024;

    /// <summary>
    /// The largest body INU takes, in memory or in a temporary file: 2 GB, the most a body could be
    /// before M19 spilled large ones to disk, kept as a ceiling (decision 69).
    /// </summary>
    internal const long MaxBodyBytes = int.MaxValue - 64;

    private const string TooLarge = "The response body is more than 2 GB, the most INU takes for one body.";

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly byte[] _buffer = new byte[16 * 1024];
    private byte[]? _scratch;
    private int _start;
    private int _end;
    private int _headBytes;

    /// <summary>When the first response byte arrived, from <see cref="TimeProvider.GetTimestamp"/>.</summary>
    public long? FirstByteTimestamp { get; private set; }

    /// <summary>
    /// True when bytes after the response are already buffered. After a 2xx answer to
    /// <c>CONNECT</c> the connection belongs to the tunnel, so the proxy should have sent nothing more.
    /// </summary>
    public bool HasBufferedBytes => _end > _start;

    /// <param name="method">The request's method: a <c>HEAD</c> response has no body, and neither does a
    /// 2xx answer to <c>CONNECT</c>, after which the connection is a tunnel (RFC 9110 §9.3.6).</param>
    public async Task<ReceivedResponse> ReadAsync(string method, CancellationToken cancellationToken)
    {
        var interim = new List<InterimResponse>();
        while (true)
        {
            _headBytes = 0;
            var (version, status, reason) = await ReadStatusLineAsync(cancellationToken).ConfigureAwait(false);
            var headers = await ReadHeaderLinesAsync(cancellationToken).ConfigureAwait(false);

            // 101 switches protocols, so it is final; every other 1xx precedes the real response.
            if (status is >= 100 and < 200 && status != 101)
            {
                interim.Add(new InterimResponse(status, reason, headers));
                continue;
            }

            var noBody = method == "HEAD" || (method == "CONNECT" && status is >= 200 and < 300);
            var (body, trailers) = await ReadBodyAsync(headers, status, noBody, cancellationToken).ConfigureAwait(false);
            // From here the caller owns the body, and its temporary file if it has one.
            return new ReceivedResponse
            {
                HttpVersion = version,
                StatusCode = status,
                ReasonPhrase = reason,
                Headers = headers,
                Trailers = trailers,
                Interim = interim,
                Body = body,
                EncodedSizeBytes = body.Length,
            };
        }
    }

    private async Task<(string Version, int Status, string Reason)> ReadStatusLineAsync(CancellationToken cancellationToken)
    {
        var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new ResponseTruncatedException("The server closed the connection without sending a response.");

        var text = Decode(line);
        // "HTTP/1.1 200 OK", or "HTTP/1.1 200" with no reason phrase at all.
        if (text.Length < 12
            || !text.StartsWith("HTTP/1.", StringComparison.Ordinal)
            || text[8] != ' '
            || !int.TryParse(text.AsSpan(9, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var status)
            || status < 100
            || (text.Length > 12 && text[12] != ' '))
        {
            throw new MalformedResponseException(
                $"The server didn't answer with an HTTP/1.x status line; it sent '{Printable(line)}'. "
                + "Check the port, and whether the server expects https:// or HTTP/2 only.");
        }

        return (text[..8], status, text.Length > 13 ? text[13..] : "");
    }

    private async Task<List<HttpHeader>> ReadHeaderLinesAsync(CancellationToken cancellationToken)
    {
        var headers = new List<HttpHeader>();
        while (true)
        {
            var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new ResponseTruncatedException("The connection closed in the middle of the response headers.");
            if (line.Length == 0)
            {
                return headers;
            }

            if (line[0] is (byte)' ' or (byte)'\t')
            {
                // Obsolete line folding (RFC 9112 §5.2): the continuation joins the previous value with a space.
                if (headers.Count == 0)
                {
                    throw new MalformedResponseException("The response's first header line starts with whitespace.");
                }

                var previous = headers[^1];
                headers[^1] = previous with { Value = previous.Value + " " + Decode(line).Trim(' ', '\t') };
                continue;
            }

            var colon = Array.IndexOf(line, (byte)':');
            if (colon <= 0)
            {
                throw new MalformedResponseException($"The response has a header line without a name and colon: '{Printable(line)}'.");
            }

            var name = Decode(line.AsSpan(0, colon));
            var value = Decode(line.AsSpan(colon + 1)).Trim(' ', '\t');
            headers.Add(new HttpHeader(name, value));
        }
    }

    private async Task<(MessageBody Body, IReadOnlyList<HttpHeader> Trailers)> ReadBodyAsync(
        List<HttpHeader> headers,
        int status,
        bool noBody,
        CancellationToken cancellationToken)
    {
        if (noBody || status is 204 or 304 or 101)
        {
            return (MessageBody.Empty, []);
        }

        var codings = headers.Where(h => h.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            .SelectMany(h => h.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        if (codings.Count > 0)
        {
            if (codings[^1].Equals("chunked", StringComparison.OrdinalIgnoreCase))
            {
                return await ReadChunkedAsync(cancellationToken).ConfigureAwait(false);
            }

            // Transfer-Encoding without chunked last: the body runs to the end of the connection.
            return (await ReadToEndAsync(cancellationToken).ConfigureAwait(false), []);
        }

        var lengths = headers.Where(h => h.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (lengths.Count > 1)
        {
            throw new MalformedResponseException($"The response has Content-Length headers that disagree ({string.Join(", ", lengths)}).");
        }

        if (lengths.Count == 1)
        {
            if (!long.TryParse(lengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out var length))
            {
                throw new MalformedResponseException($"The response's Content-Length '{lengths[0]}' isn't a whole number.");
            }

            if (length > MaxBodyBytes)
            {
                throw new MalformedResponseException($"The response body is {length} bytes, more than 2 GB, the most INU takes for one body.");
            }

            if (spill is null || length <= spill.ThresholdBytes)
            {
                var body = new byte[length];
                await ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
                return (MessageBody.FromBytes(body), []);
            }

            // Announced as larger than the threshold: straight to a temporary file.
            using var buffer = new BodyBuffer(spill, MaxBodyBytes, length);
            await CopyExactlyAsync(buffer, length, cancellationToken).ConfigureAwait(false);
            return (buffer.Complete(), []);
        }

        return (await ReadToEndAsync(cancellationToken).ConfigureAwait(false), []);
    }

    private async Task<(MessageBody, IReadOnlyList<HttpHeader>)> ReadChunkedAsync(CancellationToken cancellationToken)
    {
        using var body = new BodyBuffer(spill, MaxBodyBytes);
        try
        {
            while (true)
            {
                _headBytes = 0;
                var sizeLine = await ReadLineAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new ResponseTruncatedException($"The connection closed after {body.Length} bytes of a chunked body, before its last chunk.");
                var sizeText = Decode(sizeLine);
                var extension = sizeText.IndexOf(';', StringComparison.Ordinal);
                if (extension >= 0)
                {
                    sizeText = sizeText[..extension];
                }

                if (!long.TryParse(sizeText.Trim(' ', '\t'), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size) || size < 0)
                {
                    throw new MalformedResponseException($"The chunked body has a malformed chunk size line: '{Printable(sizeLine)}'.");
                }

                if (size == 0)
                {
                    var trailers = await ReadHeaderLinesAsync(cancellationToken).ConfigureAwait(false);
                    return (body.Complete(), trailers);
                }

                if (body.Length + size > MaxBodyBytes)
                {
                    throw new MalformedResponseException(TooLarge);
                }

                await CopyExactlyAsync(body, size, cancellationToken).ConfigureAwait(false);

                var end = await ReadLineAsync(cancellationToken).ConfigureAwait(false)
                    ?? throw new ResponseTruncatedException($"The connection closed after {body.Length} bytes of a chunked body, before its last chunk.");
                if (end.Length != 0)
                {
                    throw new MalformedResponseException("A chunk in the chunked body is longer than its size line says.");
                }
            }
        }
        catch (BodyLimitException)
        {
            throw new MalformedResponseException(TooLarge);
        }
    }

    private async Task<MessageBody> ReadToEndAsync(CancellationToken cancellationToken)
    {
        using var body = new BodyBuffer(spill, MaxBodyBytes);
        try
        {
            await body.WriteAsync(_buffer.AsMemory(_start, _end - _start), cancellationToken).ConfigureAwait(false);
            _start = _end;
            while (await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                await body.WriteAsync(_buffer.AsMemory(_start, _end - _start), cancellationToken).ConfigureAwait(false);
                _start = _end;
            }
        }
        catch (BodyLimitException)
        {
            throw new MalformedResponseException(TooLarge);
        }

        return body.Complete();
    }

    /// <summary>Moves exactly <paramref name="count"/> body bytes from the connection into <paramref name="body"/>, a part at a time.</summary>
    private async Task CopyExactlyAsync(BodyBuffer body, long count, CancellationToken cancellationToken)
    {
        var total = count;
        var buffered = (int)Math.Min(_end - _start, count);
        await body.WriteAsync(_buffer.AsMemory(_start, buffered), cancellationToken).ConfigureAwait(false);
        _start += buffered;
        count -= buffered;

        if (count == 0)
        {
            return;
        }

        // Straight from the connection in large reads, past the small line buffer.
        _scratch ??= new byte[MessageBody.ChunkBytes];
        while (count > 0)
        {
            var read = await stream.ReadAsync(_scratch.AsMemory(0, (int)Math.Min(_scratch.Length, count)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new ResponseTruncatedException($"The connection closed after {total - count} of {total} body bytes.");
            }

            MarkFirstByte();
            await body.WriteAsync(_scratch.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            count -= read;
        }
    }

    private async Task ReadExactlyAsync(Memory<byte> destination, CancellationToken cancellationToken)
    {
        var total = destination.Length;
        var buffered = Math.Min(_end - _start, destination.Length);
        _buffer.AsSpan(_start, buffered).CopyTo(destination.Span);
        _start += buffered;
        destination = destination[buffered..];

        while (destination.Length > 0)
        {
            var read = await stream.ReadAsync(destination, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new ResponseTruncatedException(
                    $"The connection closed after {total - destination.Length} of {total} body bytes.");
            }

            MarkFirstByte();
            destination = destination[read..];
        }
    }

    /// <summary>One line without its line ending (CRLF, or a bare LF as RFC 9112 §2.2 allows), or <c>null</c> at end of stream.</summary>
    private async Task<byte[]?> ReadLineAsync(CancellationToken cancellationToken)
    {
        List<byte>? spill = null;
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (newline >= 0)
            {
                var segment = _buffer.AsSpan(_start, newline - _start);
                _headBytes += newline - _start + 1;
                _start = newline + 1;
                byte[] line;
                if (spill is null)
                {
                    line = segment.ToArray();
                }
                else
                {
                    spill.AddRange(segment);
                    line = [.. spill];
                }

                CheckHeadSize();
                return line.Length > 0 && line[^1] == '\r' ? line[..^1] : line;
            }

            spill ??= [];
            spill.AddRange(_buffer.AsSpan(_start, _end - _start));
            _headBytes += _end - _start;
            _start = _end;
            CheckHeadSize();

            if (!await FillAsync(cancellationToken).ConfigureAwait(false))
            {
                return spill.Count == 0 ? null : throw new ResponseTruncatedException("The connection closed in the middle of a response line.");
            }
        }
    }

    private void CheckHeadSize()
    {
        if (_headBytes > MaxHeadBytes)
        {
            throw new MalformedResponseException("The response's status line and headers run past 1 MB without ending.");
        }
    }

    private async Task<bool> FillAsync(CancellationToken cancellationToken)
    {
        _start = 0;
        _end = 0;
        var read = await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return false;
        }

        MarkFirstByte();
        _end = read;
        return true;
    }

    private void MarkFirstByte() => FirstByteTimestamp ??= time.GetTimestamp();

    /// <summary>Header text as UTF-8 when it is valid UTF-8, otherwise Latin-1, which maps every byte to one character (decision 27).</summary>
    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static string Printable(ReadOnlySpan<byte> bytes)
    {
        var shown = bytes[..Math.Min(bytes.Length, 60)];
        var builder = new StringBuilder(shown.Length);
        foreach (var b in shown)
        {
            builder.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        }

        return bytes.Length > shown.Length ? builder.Append('…').ToString() : builder.ToString();
    }
}
