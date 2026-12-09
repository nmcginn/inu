using System.Globalization;
using System.Text.RegularExpressions;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// The few JavaScript string and number rules Bruno's <c>.bru</c> reader relies on, so INU reads a
/// value as Bruno does: <c>String.prototype.trim</c>, <c>Number()</c>, and <c>parseInt(s, 10)</c>.
/// </summary>
internal static partial class JsText
{
    /// <summary>
    /// <c>trim()</c>: JavaScript's WhiteSpace and LineTerminator characters. Unlike .NET's
    /// <c>Trim()</c>, it takes off U+FEFF and leaves U+0085.
    /// </summary>
    public static string Trim(string text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return start == 0 && end == text.Length ? text : text[start..end];
    }

    // JavaScript's WhiteSpace (tab, VT, FF, space, NBSP, BOM, and Unicode's Zs) and LineTerminator
    // (LF, CR, LS, PS), by code point.
    private static bool IsWhiteSpace(char c) => (int)c switch
    {
        0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x20 or 0xA0 or 0x1680 or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 or 0xFEFF => true,
        >= 0x2000 and <= 0x200A => true,
        _ => false,
    };

    /// <summary>
    /// <c>Number(text)</c>: trimmed, empty is 0, decimal with an optional sign and exponent, or
    /// <c>0x</c>, <c>0o</c>, and <c>0b</c> without one, or plus or minus Infinity; anything else is NaN.
    /// </summary>
    public static double Number(string text)
    {
        var trimmed = Trim(text);
        if (trimmed.Length == 0)
        {
            return 0;
        }

        if (trimmed.Length > 2 && trimmed[0] == '0' && trimmed[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
        {
            var radix = trimmed[1] switch { 'x' or 'X' => 16, 'o' or 'O' => 8, _ => 2 };
            double value = 0;
            foreach (var c in trimmed.AsSpan(2))
            {
                var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? char.ToLowerInvariant(c) - 'a' + 10 : 99;
                if (digit >= radix)
                {
                    return double.NaN;
                }

                value = (value * radix) + digit;
            }

            return value;
        }

        var match = DecimalLiteral().Match(trimmed);
        if (!match.Success)
        {
            return double.NaN;
        }

        if (match.Groups["infinity"].Success)
        {
            return trimmed[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        }

        return double.Parse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary><c>parseInt(text, 10)</c>: leading white space, a sign, and as many digits as there are; NaN without one.</summary>
    public static double ParseInt(string text)
    {
        var trimmed = Trim(text);
        var i = 0;
        var negative = false;
        if (i < trimmed.Length && trimmed[i] is '+' or '-')
        {
            negative = trimmed[i] == '-';
            i++;
        }

        var start = i;
        while (i < trimmed.Length && char.IsAsciiDigit(trimmed[i]))
        {
            i++;
        }

        if (i == start)
        {
            return double.NaN;
        }

        var value = double.Parse(trimmed.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    [GeneratedRegex(@"^[+-]?(?:(?<infinity>Infinity)|(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalLiteral();
}
