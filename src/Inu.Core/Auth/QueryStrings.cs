using System.Globalization;
using System.Text;
using Inu.Core.Collections;

namespace Inu.Core.Auth;

/// <summary>The two encodings a token request uses, as Bruno's libraries write them (decision 133).</summary>
internal static class QueryStrings
{
    /// <summary>
    /// A form body as <c>qs.stringify</c> 6 writes a plain object: <c>name=value</c> joined with
    /// <c>&amp;</c>, each percent-encoded as RFC 3986 says (only letters, digits, and <c>-._~</c> kept;
    /// a space is <c>%20</c>). The pairs are in the object's own order, which JavaScript gives as
    /// its integer-like names first, smallest first, then the rest as they were added.
    /// </summary>
    public static string Stringify(IReadOnlyList<(string Name, string Value)> data)
    {
        var ordered = data.Select((pair, index) => (pair, index, number: ArrayIndex(pair.Name)))
            .OrderBy(p => p.number is null ? 1 : 0)
            .ThenBy(p => p.number ?? 0)
            .ThenBy(p => p.index)
            .Select(p => p.pair);
        var text = new StringBuilder();
        foreach (var (name, value) in ordered)
        {
            if (text.Length > 0)
            {
                text.Append('&');
            }

            Encode(text, name);
            text.Append('=');
            Encode(text, value);
        }

        return text.ToString();
    }

    /// <summary>
    /// <paramref name="url"/> with <c>name=value</c> added at the end of its query, as
    /// <c>URLSearchParams.append</c> adds it (form-encoded); the rest of the URL stays as written,
    /// as INU keeps every URL (decision 83), and the fragment stays last.
    /// </summary>
    public static string Append(string url, string name, string value)
    {
        var pair = FormUrlEncoding.Encode([(name, value)]);
        var fragment = url.IndexOf('#', StringComparison.Ordinal);
        var end = fragment < 0 ? url.Length : fragment;
        var question = url.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || question > end)
        {
            return url[..end] + "?" + pair + url[end..];
        }

        var separator = question == end - 1 || url[end - 1] == '&' ? "" : "&";
        return url[..end] + separator + pair + url[end..];
    }

    /// <summary>JavaScript's array index: a canonical decimal integer below 2³² − 1, which an object lists first.</summary>
    private static uint? ArrayIndex(string name) =>
        name.Length > 0 && (name == "0" || name[0] != '0') && name.All(char.IsAsciiDigit)
        && uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number != uint.MaxValue
            ? number
            : null;

    private static void Encode(StringBuilder text, string value)
    {
        Span<byte> utf8 = stackalloc byte[4];
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~')
            {
                text.Append(c);
                continue;
            }

            var rune = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])
                ? new Rune(c, value[++i])
                : Rune.IsValid(c) ? new Rune(c) : Rune.ReplacementChar;
            var length = rune.EncodeToUtf8(utf8);
            for (var b = 0; b < length; b++)
            {
                text.Append('%').Append(utf8[b].ToString("X2", CultureInfo.InvariantCulture));
            }
        }
    }
}
