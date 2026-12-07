using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Inu.Core.Http;

/// <summary>
/// Undoes the response's <c>Content-Encoding</c> (gzip, deflate, br) with the BCL's own decoders.
/// Anything it can't decode is returned exactly as received, with a note saying why, never guessed at.
/// </summary>
internal static class ContentDecoder
{
    /// <summary>The most a decoded body may grow to in memory, the same 2 GB ceiling as a received body until M5.</summary>
    public const long DefaultMaxDecodedBytes = int.MaxValue - 64;

    public static async Task<ReceivedResponse> DecodeAsync(
        ReceivedResponse response,
        bool enabled,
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

        try
        {
            var body = response.Body;
            // Codings are listed in the order they were applied, so they come off in reverse.
            for (var i = codings.Count - 1; i >= 0; i--)
            {
                body = await DecodeOneAsync(codings[i], body, maxDecodedBytes, cancellationToken).ConfigureAwait(false);
            }

            return response with { Body = body, Decoding = ContentDecoding.Decoded };
        }
        catch (DecodedTooLargeException)
        {
            return response with
            {
                Decoding = ContentDecoding.Failed,
                DecodingNote = $"The {string.Join(", ", codings)}-encoded body decodes to more than {maxDecodedBytes} bytes, more than INU holds in memory; it is shown as received.",
            };
        }
        catch (InvalidDataException e)
        {
            return response with
            {
                Decoding = ContentDecoding.Failed,
                DecodingNote = $"The body says it is {string.Join(", ", codings)}-encoded but didn't decode ({e.Message}); it is shown as received.",
            };
        }
    }

    private static Task<ReadOnlyMemory<byte>> DecodeOneAsync(
        string coding,
        ReadOnlyMemory<byte> encoded,
        long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        if (coding == "deflate")
        {
            // RFC 9110 says deflate means zlib-wrapped, but some servers send raw deflate.
            // A zlib stream starts with a header whose first two bytes are a multiple of 31.
            var span = encoded.Span;
            var isZlib = span.Length >= 2 && (span[0] & 0x0F) == 8 && ((span[0] << 8) | span[1]) % 31 == 0;
            return InflateAsync(encoded, s => isZlib ? new ZLibStream(s, CompressionMode.Decompress) : new DeflateStream(s, CompressionMode.Decompress), maxDecodedBytes, cancellationToken);
        }

        return coding == "br"
            ? InflateAsync(encoded, s => new BrotliStream(s, CompressionMode.Decompress), maxDecodedBytes, cancellationToken)
            : InflateAsync(encoded, s => new GZipStream(s, CompressionMode.Decompress), maxDecodedBytes, cancellationToken);
    }

    private static async Task<ReadOnlyMemory<byte>> InflateAsync(
        ReadOnlyMemory<byte> encoded,
        Func<Stream, Stream> decoder,
        long maxDecodedBytes,
        CancellationToken cancellationToken)
    {
        using var input = MemoryMarshal.TryGetArray(encoded, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(encoded.ToArray(), writable: false);
        using var decoding = decoder(input);
        using var output = new MemoryStream((int)Math.Min(encoded.Length * 4L, Math.Min(maxDecodedBytes, 64 * 1024 * 1024)));
        var buffer = new byte[81920];
        int read;
        // Copied by hand, not CopyToAsync, so a small body that inflates enormously (a
        // decompression bomb) stops at the limit instead of exhausting memory.
        while ((read = await decoding.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (output.Length + read > maxDecodedBytes)
            {
                throw new DecodedTooLargeException();
            }

            output.Write(buffer, 0, read);
        }

        return new ReadOnlyMemory<byte>(output.GetBuffer(), 0, (int)output.Length);
    }

    private sealed class DecodedTooLargeException : Exception;
}
