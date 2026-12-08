using System.Text;
using Inu.Core.Http;

namespace Inu.Core.Bodies;

/// <summary>The name a "save to file" dialog suggests for a response body. Only a suggestion: the user picks the file.</summary>
public static class BodyFileName
{
    private const int MaxLength = 120;

    private static readonly (string MediaType, string Extension)[] Extensions =
    [
        ("application/json", ".json"),
        ("text/json", ".json"),
        ("application/xml", ".xml"),
        ("text/xml", ".xml"),
        ("text/html", ".html"),
        ("text/plain", ".txt"),
        ("text/csv", ".csv"),
        ("image/png", ".png"),
        ("image/jpeg", ".jpg"),
        ("image/gif", ".gif"),
        ("image/webp", ".webp"),
        ("image/svg+xml", ".svg"),
        ("application/pdf", ".pdf"),
        ("application/zip", ".zip"),
        ("application/gzip", ".gz"),
        ("application/octet-stream", ".bin"),
    ];

    /// <summary>
    /// The <c>filename</c> in <c>Content-Disposition</c>, else the URL's last path segment, else
    /// <c>response</c>; given an extension from <c>Content-Type</c> when it has none, and with any
    /// character a file name can't hold on Windows or macOS replaced by <c>_</c>.
    /// </summary>
    public static string Suggest(string? url, IReadOnlyList<HttpHeader> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var contentType = Header(headers, "Content-Type");
        var name = FromContentDisposition(Header(headers, "Content-Disposition")) ?? FromUrl(url) ?? "response";
        name = Clean(name);
        if (name.Length == 0 || name.Trim('.').Length == 0)
        {
            name = "response";
        }

        if (!Path.HasExtension(name) && ExtensionFor(contentType) is { } extension)
        {
            name += extension;
        }

        return name;
    }

    private static string? Header(IReadOnlyList<HttpHeader> headers, string name) =>
        headers.FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string? ExtensionFor(string? contentType)
    {
        if (contentType is null)
        {
            return null;
        }

        var mediaType = contentType.Split(';')[0].Trim();
        foreach (var (type, extension) in Extensions)
        {
            if (mediaType.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                return extension;
            }
        }

        return mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase) ? ".json"
            : mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) ? ".xml"
            : null;
    }

    /// <summary>RFC 6266: <c>filename*=UTF-8''…</c> wins over <c>filename=…</c>.</summary>
    private static string? FromContentDisposition(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string? plain = null;
        foreach (var parameter in value.Split(';', StringSplitOptions.TrimEntries).Skip(1))
        {
            var equals = parameter.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var key = parameter[..equals].Trim();
            var raw = parameter[(equals + 1)..].Trim();
            if (key.Equals("filename*", StringComparison.OrdinalIgnoreCase))
            {
                var quote = raw.IndexOf("''", StringComparison.Ordinal);
                if (quote > 0 && raw[..quote].Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                {
                    var decoded = Uri.UnescapeDataString(raw[(quote + 2)..]);
                    if (decoded.Length > 0)
                    {
                        return decoded;
                    }
                }
            }
            else if (key.Equals("filename", StringComparison.OrdinalIgnoreCase))
            {
                plain = raw.Trim('"');
            }
        }

        return string.IsNullOrWhiteSpace(plain) ? null : plain;
    }

    private static string? FromUrl(string? url)
    {
        if (url is null || !RequestUrl.TryParse(url, out var parsed, out _))
        {
            return null;
        }

        var path = parsed.RequestTarget;
        var end = path.IndexOfAny(['?', '#']);
        if (end >= 0)
        {
            path = path[..end];
        }

        var segment = path[(path.LastIndexOf('/') + 1)..];
        if (segment.Length == 0)
        {
            return null;
        }

        try
        {
            return Uri.UnescapeDataString(segment);
        }
        catch (UriFormatException)
        {
            return segment;
        }
    }

    /// <summary>Anything that isn't allowed in a Windows or macOS file name becomes <c>_</c>, and the name is kept short.</summary>
    private static string Clean(string name)
    {
        // A name from a header could try to climb out of the folder the user picks: keep the last part only.
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var cleaned = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            cleaned.Append(c < 0x20 || c == 0x7F || "<>:\"|?*".Contains(c, StringComparison.Ordinal) ? '_' : c);
        }

        var result = cleaned.ToString().Trim().TrimEnd('.');
        return result.Length > MaxLength ? result[..MaxLength] : result;
    }
}
