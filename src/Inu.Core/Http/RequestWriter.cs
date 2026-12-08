using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Inu.Core.Http;

/// <summary>
/// Turns a <see cref="RequestSpec"/> into the exact HTTP/1.1 bytes the engine writes, or explains
/// why it can't be sent as specified. Nothing is added, re-cased, merged, or reordered (decision 27).
/// </summary>
internal static class RequestWriter
{
    private const string TokenSymbols = "!#$%&'*+-.^_`|~";

    /// <summary>The request head, plus how to frame the body after it.</summary>
    internal sealed record Prepared(byte[] Head, ReadOnlyMemory<byte> Body, bool ChunkedBody);

    /// <param name="absoluteForm">Write the request line with the whole URL (<c>GET http://host/path HTTP/1.1</c>),
    /// as a request to an HTTP proxy is written (RFC 9112 §3.2.2). The headers are the same either way.</param>
    public static bool TryPrepare(
        RequestSpec spec,
        RequestUrl url,
        bool absoluteForm,
        [NotNullWhen(true)] out Prepared? prepared,
        [NotNullWhen(false)] out string? error)
    {
        prepared = null;

        if (!IsToken(spec.Method))
        {
            error = spec.Method.Length == 0
                ? "The method is empty. Use GET, POST, or any other HTTP method name."
                : $"'{spec.Method}' isn't a valid HTTP method name: it may contain only letters, digits, and !#$%&'*+-.^_`|~.";
            return false;
        }

        foreach (var header in spec.Headers)
        {
            if (!IsToken(header.Name))
            {
                error = header.Name.Length == 0
                    ? "A header has an empty name. Give it a name, or remove it."
                    : $"'{header.Name}' isn't a valid header name: it may contain only letters, digits, and !#$%&'*+-.^_`|~.";
                return false;
            }

            if (header.Separator.Length == 0 || header.Separator[0] != ':' || header.Separator.AsSpan(1).IndexOfAnyExcept(' ', '\t') >= 0)
            {
                error = $"The {header.Name} header's separator must be a colon followed only by spaces or tabs.";
                return false;
            }

            if (header.Value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            {
                error = $"The value of the {header.Name} header contains a line break or NUL. Remove it; it would split the header.";
                return false;
            }
        }

        if (!TryChooseFraming(spec, out var chunked, out error))
        {
            return false;
        }

        var head = new StringBuilder(256);
        head.Append(spec.Method).Append(' ').Append(absoluteForm ? url.WireUrl : url.RequestTarget).Append(" HTTP/1.1\r\n");
        foreach (var header in spec.Headers)
        {
            head.Append(header.Name).Append(header.Separator).Append(header.Value).Append("\r\n");
        }

        head.Append("\r\n");

        // Header values go out as UTF-8, the bytes a UTF-8 terminal or editor holds for what was typed.
        prepared = new Prepared(Encoding.UTF8.GetBytes(head.ToString()), spec.Body, chunked);
        error = null;
        return true;
    }

    /// <summary>
    /// A body is only the body if the headers say how long it is. Without that, the server reads
    /// these bytes as the start of another request, so rather than add a header or send something
    /// the user didn't mean, the mismatch is refused with what to change (decision 27).
    /// </summary>
    private static bool TryChooseFraming(RequestSpec spec, out bool chunked, [NotNullWhen(false)] out string? error)
    {
        chunked = false;
        var bodyLength = spec.Body.Length;

        var lengths = spec.Headers.Where(h => Is(h, "Content-Length")).Select(h => h.Value.Trim()).ToList();
        var codings = spec.Headers.Where(h => Is(h, "Transfer-Encoding"))
            .SelectMany(h => h.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        var hasTransferEncoding = spec.Headers.Any(h => Is(h, "Transfer-Encoding"));

        if (hasTransferEncoding && lengths.Count > 0)
        {
            error = "The request has both Content-Length and Transfer-Encoding headers, which servers may read differently. Remove one.";
            return false;
        }

        if (hasTransferEncoding)
        {
            if (codings.Count == 0 || !codings[^1].Equals("chunked", StringComparison.OrdinalIgnoreCase))
            {
                error = "INU can send a body with Transfer-Encoding only when the last coding is chunked. Use Transfer-Encoding: chunked, or Content-Length.";
                return false;
            }

            chunked = true;
            error = null;
            return true;
        }

        if (lengths.Count > 0)
        {
            if (lengths.Distinct(StringComparer.Ordinal).Count() > 1)
            {
                error = $"The request has Content-Length headers that disagree ({string.Join(", ", lengths)}). Keep one.";
                return false;
            }

            if (!long.TryParse(lengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out var declared))
            {
                error = $"Content-Length '{lengths[0]}' isn't a whole number of bytes.";
                return false;
            }

            if (declared != bodyLength)
            {
                error = $"Content-Length says {declared} bytes but the body is {bodyLength}. Set Content-Length: {bodyLength}, or remove the header.";
                return false;
            }

            error = null;
            return true;
        }

        if (bodyLength > 0)
        {
            error = $"The body is {bodyLength} bytes but no header gives its length, so the server would not read it as the body. Add Content-Length: {bodyLength}.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool Is(HttpHeader header, string name) => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool IsToken(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || TokenSymbols.Contains(c, StringComparison.Ordinal));
}
