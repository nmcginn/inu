namespace Inu.Core.Http;

/// <summary>What a <c>Content-Type</c> value says about a body, by its media type and charset only. Shared so both front ends judge a body the same way.</summary>
public static class MediaTypes
{
    /// <summary>
    /// <c>application/json</c>, <c>text/json</c>, or any <c>+json</c> type, in UTF-8 or with no
    /// charset (JSON is UTF-8 by definition). A body under any other charset is left alone.
    /// </summary>
    public static bool IsJson(string? contentType)
    {
        if (contentType is null)
        {
            return false;
        }

        var parts = contentType.Split(';', StringSplitOptions.TrimEntries);
        var mediaType = parts[0];
        var json = mediaType.EndsWith("/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
        if (!json)
        {
            return false;
        }

        foreach (var parameter in parts.Skip(1))
        {
            var equals = parameter.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && parameter[..equals].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                var charset = parameter[(equals + 1)..].Trim().Trim('"');
                return charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase) || charset.Equals("utf8", StringComparison.OrdinalIgnoreCase);
            }
        }

        return true;
    }

    /// <summary>
    /// curl's test for a body that would mess up a terminal: any NUL byte. PNG, gzip, and most
    /// other binary formats have one within their first few bytes; text in UTF-8, Latin-1, or
    /// Shift_JIS never does.
    /// </summary>
    public static bool IsBinary(ReadOnlySpan<byte> body) => body.IndexOf((byte)0) >= 0;

    /// <inheritdoc cref="IsBinary(ReadOnlySpan{byte})"/>
    /// <remarks>A body in a file is read a chunk at a time, stopping at the first NUL byte.</remarks>
    public static bool IsBinary(MessageBody body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var binary = false;
        body.Scan(
            0,
            chunk =>
            {
                binary = IsBinary(chunk);
                return !binary;
            },
            cancellationToken);
        return binary;
    }
}
