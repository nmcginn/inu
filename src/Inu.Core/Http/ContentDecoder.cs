using System.IO.Compression;

namespace Inu.Core.Http;

/// <summary>
/// Undoes the response's <c>Content-Encoding</c> (gzip, deflate, br) with the BCL's own decoders.
/// Anything it can't decode is returned exactly as received, with a note saying why, never guessed at.
/// </summary>
internal static class ContentDecoder
{
    /// <summary>The most a decoded body may grow to, the same 2 GB ceiling as a received body (decision 69).</summary>
    public const long DefaultMaxDecodedBytes = ResponseReader.MaxBodyBytes;

    /// <summary>
    /// The response with its body decoded. A decoded body over the spill threshold goes to its own
    /// temporary file. When decoding succeeds the encoded body is disposed, since nothing keeps it;
    /// when it fails, the encoded body is kept and returned as received.
    /// </summary>
    public static async Task<ReceivedResponse> DecodeAsync(
        ReceivedResponse response,
        bool enabled,
        SpillSettings? spill,
        CancellationToken cancellationToken,
        long maxDecodedBytes = DefaultMaxDecodedBytes)
    {
        var codings = response.HeaderValues("Content-Encoding")
            .SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Where(c => !c.Equals("identity", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.ToLowerInvariant())
            .ToList();

        if (codings.Count == 0)
        {
            return response;
        }

        if (!enabled)
        {
            return response with { Decoding = ContentDecoding.Skipped };
        }

        var unsupported = codings.FirstOrDefault(c => c is not ("gzip" or "x-gzip" or "deflate" or "br"));
        if (unsupported is not null)
        {
            return response with
            {
                Decoding = ContentDecoding.Unsupported,
                DecodingNote = $"The body is {string.Join(", ", codings)}-encoded and INU can't decode {unsupported}; it is shown as received.",
            };
        }

        if (response.Body.IsEmpty)
        {
            return response;
        }

        var body = response.Body;
        try
        {
            // Codings are listed in the order they were applied, so they come off in reverse.
            for (var i = codings.Count - 1; i >= 0; i--)
            {
                var decoded = await DecodeOneAsync(codings[i], body, spill, maxDecodedBytes, cancellationToken).ConfigureAwait(false);
                if (!ReferenceEquals(body, response.Body))
                {
                    // An intermediate layer of a body with more than one coding.
                    body.Dispose();
                }

                body = decoded;
            }

            response.Body.Dispose();
            return response with { Body = body, Decoding = ContentDecoding.Decoded };
        }
        catch (Exception e) when (e is BodyLimitException or InvalidDataException)
        {
            if (!ReferenceEquals(body, response.Body))
            {
                body.Dispose();
            }

            return response with
            {
                Decoding = ContentDecoding.Failed,
                DecodingNote = e is BodyLimitException
                    ? $"The {string.Join(", ", codings)}-encoded body decodes to more than {maxDecodedBytes} bytes, more than INU takes for one body; it is shown as received."
                    : $"The body says it is {string.Join(", ", codings)}-encoded but didn't decode ({e.Message}); it is shown as received.",
            };
        }
        catch
        {
            // Cancelled, or the temporary file failed: the caller still owns the encoded body.
            if (!ReferenceEquals(body, response.Body))
            {
                body.Dispose();
            }

            throw;
        }
    }

    private static Task<MessageBody> DecodeOneAsync(
        string coding,
        MessageBody encoded,
        SpillSettings? spill,
        long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        if (coding == "deflate")
        {
            // RFC 9110 says deflate means zlib-wrapped, but some servers send raw deflate.
            // A zlib stream starts with a header whose first two bytes are a multiple of 31.
            var span = encoded.ReadPrefix(2).Span;
            var isZlib = span.Length >= 2 && (span[0] & 0x0F) == 8 && ((span[0] << 8) | span[1]) % 31 == 0;
            return InflateAsync(encoded, s => isZlib ? new ZLibStream(s, CompressionMode.Decompress) : new DeflateStream(s, CompressionMode.Decompress), spill, maxDecodedBytes, cancellationToken);
        }

        return coding == "br"
            ? InflateAsync(encoded, s => new BrotliStream(s, CompressionMode.Decompress), spill, maxDecodedBytes, cancellationToken)
            : InflateAsync(encoded, s => new GZipStream(s, CompressionMode.Decompress), spill, maxDecodedBytes, cancellationToken);
    }

    private static async Task<MessageBody> InflateAsync(
        MessageBody encoded,
        Func<Stream, Stream> decoder,
        SpillSettings? spill,
        long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        using var input = encoded.OpenRead();
        using var decoding = decoder(input);
        using var output = new BodyBuffer(spill, maxDecodedBytes);
        var buffer = new byte[81920];
        int read;
        // Copied by hand, not CopyToAsync, so a small body that inflates enormously (a
        // decompression bomb) stops at the limit instead of filling memory or the disk.
        while ((read = await decoding.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return output.Complete();
    }
}
