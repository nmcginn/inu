using System.Text;

namespace Inu.Core.Bodies;

/// <summary>
/// The text encoding a body is decoded with, chosen the way a browser chooses it: a byte order
/// mark first, then the <c>charset</c> in <c>Content-Type</c>, then UTF-8 (decision 67).
/// </summary>
/// <param name="Encoding">What decodes the body. Bytes it can't decode come out as U+FFFD.</param>
/// <param name="PreambleBytes">The length of the byte order mark at the start of the body, which isn't shown.</param>
/// <param name="Declared">Whether the server named this encoding (a charset or a byte order mark), rather than INU assuming UTF-8.</param>
/// <param name="Note">Why the encoding isn't the one the server named, when it isn't.</param>
public sealed record BodyCharset(Encoding Encoding, int PreambleBytes, bool Declared, string? Note)
{
    /// <summary>UTF-16 and UTF-32 put NUL bytes in ordinary text, so curl's binary test doesn't apply to them.</summary>
    public bool IsWide => Encoding.CodePage is 1200 or 1201 or 12000 or 12001;

    public bool IsUtf8 => Encoding.CodePage == 65001;

    /// <summary>The encoding's usual name, for display: <c>utf-8</c>, <c>shift_jis</c>, <c>windows-1252</c>.</summary>
    public string Name => Encoding.WebName;

    public static BodyCharset Resolve(string? contentType, ReadOnlySpan<byte> body)
    {
        // A byte order mark beats any label, as it does in browsers (WHATWG Encoding, "decode").
        if (body.StartsWith("﻿"u8))
        {
            return new BodyCharset(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 3, Declared: true, null);
        }

        if (body.Length >= 2 && body[0] == 0xFE && body[1] == 0xFF)
        {
            return new BodyCharset(Encoding.BigEndianUnicode, 2, Declared: true, null);
        }

        if (body.Length >= 2 && body[0] == 0xFF && body[1] == 0xFE)
        {
            return new BodyCharset(Encoding.Unicode, 2, Declared: true, null);
        }

        var label = CharsetParameter(contentType);
        if (label is null)
        {
            return new BodyCharset(Encoding.UTF8, 0, Declared: false, null);
        }

        if (Find(label) is { } encoding)
        {
            return new BodyCharset(encoding, 0, Declared: true, null);
        }

        return new BodyCharset(Encoding.UTF8, 0, Declared: false, $"INU doesn't know the charset \"{label}\", so the body is shown as UTF-8.");
    }

    /// <summary>The <c>charset</c> parameter of a <c>Content-Type</c> value, unquoted, or <c>null</c>.</summary>
    public static string? CharsetParameter(string? contentType)
    {
        if (contentType is null)
        {
            return null;
        }

        foreach (var parameter in contentType.Split(';', StringSplitOptions.TrimEntries).Skip(1))
        {
            var equals = parameter.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && parameter[..equals].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                var value = parameter[(equals + 1)..].Trim().Trim('"').Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }

    private static Encoding? Find(string label)
    {
        // Browsers read these three labels as windows-1252, which differs from Latin-1 only in
        // 0x80 to 0x9F: control characters in Latin-1 that no server means, and €, “, ”, and —
        // in windows-1252, which servers send under a Latin-1 label all the time (WHATWG Encoding).
        if (label.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase)
            || label.Equals("latin1", StringComparison.OrdinalIgnoreCase)
            || label.Equals("us-ascii", StringComparison.OrdinalIgnoreCase)
            || label.Equals("ascii", StringComparison.OrdinalIgnoreCase))
        {
            label = "windows-1252";
        }

        // The code pages .NET doesn't build in (Shift_JIS, EUC-KR, windows-125x, KOI8-R, ...)
        // come from the provider, asked directly so nothing is registered process-wide. It
        // answers null for a name it doesn't know, and for the built-in ones.
        if (CodePagesEncodingProvider.Instance.GetEncoding(label) is { } codePage)
        {
            return codePage;
        }

        try
        {
            return Encoding.GetEncoding(label);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            // A name nobody knows: the caller says so and falls back to UTF-8.
            return null;
        }
    }
}
