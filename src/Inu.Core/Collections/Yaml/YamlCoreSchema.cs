using System.Globalization;
using System.Text;

namespace Inu.Core.Collections.Yaml;

/// <summary>
/// What a plain scalar means under YAML 1.2's core schema, the one Bruno's YAML library (<c>yaml</c>
/// 2.x) reads with, and the text Bruno then makes of it. Bruno turns every value it needs as text
/// back into one with JavaScript's <c>String()</c>, so a header written <c>value: 1.0</c> is sent
/// as <c>1</c>. INU reads it the same way, so a collection sends the same request from either tool.
/// </summary>
public static class YamlCoreSchema
{
    public static bool IsNull(string plain) => plain is "" or "~" or "null" or "Null" or "NULL";

    public static bool? ToBoolean(string plain) => plain switch
    {
        "true" or "True" or "TRUE" => true,
        "false" or "False" or "FALSE" => false,
        _ => null,
    };

    /// <summary>The number a plain scalar is, or <c>null</c> when it is text.</summary>
    public static double? ToNumber(string plain)
    {
        if (plain.Length == 0)
        {
            return null;
        }

        switch (plain)
        {
            case ".inf" or ".Inf" or ".INF" or "+.inf" or "+.Inf" or "+.INF":
                return double.PositiveInfinity;
            case "-.inf" or "-.Inf" or "-.INF":
                return double.NegativeInfinity;
            case ".nan" or ".NaN" or ".NAN":
                return double.NaN;
        }

        if (plain.Length > 2 && plain[0] == '0' && (plain[1] == 'x' || plain[1] == 'o'))
        {
            var radix = plain[1] == 'x' ? 16 : 8;
            double value = 0;
            for (var i = 2; i < plain.Length; i++)
            {
                var digit = HexValue(plain[i]);
                if (digit < 0 || digit >= radix)
                {
                    return null;
                }

                value = (value * radix) + digit;
            }

            return value;
        }

        // [-+]? ( digits | digits . digits? | . digits ) ( [eE] [-+]? digits )?, where an integer
        // has neither the point nor the exponent.
        var at = 0;
        if (plain[at] is '+' or '-')
        {
            at++;
        }

        var intDigits = CountDigits(plain, at);
        at += intDigits;
        var fractionDigits = 0;
        var hasPoint = at < plain.Length && plain[at] == '.';
        if (hasPoint)
        {
            at++;
            fractionDigits = CountDigits(plain, at);
            at += fractionDigits;
        }

        if (intDigits == 0 && fractionDigits == 0)
        {
            return null;
        }

        if (at < plain.Length && plain[at] is 'e' or 'E')
        {
            at++;
            if (at < plain.Length && plain[at] is '+' or '-')
            {
                at++;
            }

            var exponentDigits = CountDigits(plain, at);
            if (exponentDigits == 0)
            {
                return null;
            }

            at += exponentDigits;
        }

        if (at != plain.Length)
        {
            return null;
        }

        return double.Parse(plain, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>JavaScript's <c>String(value)</c> of what a plain scalar reads as; <c>null</c> for null.</summary>
    public static string? ToJavaScriptString(string plain)
    {
        if (IsNull(plain))
        {
            return null;
        }

        if (ToBoolean(plain) is { } boolean)
        {
            return boolean ? "true" : "false";
        }

        return ToNumber(plain) is { } number ? FormatNumber(number) : plain;
    }

    /// <summary>
    /// ECMAScript's Number::toString: the shortest digits that read back as the same double, laid
    /// out in plain notation from 1e-6 up to 1e21 and in exponent notation outside that.
    /// </summary>
    public static string FormatNumber(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "Infinity" : "-Infinity";
        }

        if (value == 0)
        {
            return "0";
        }

        // .NET's round-trip format gives the same shortest digits; only the layout differs.
        var roundTrip = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponentAt = roundTrip.IndexOf('E', StringComparison.Ordinal);
        var mantissa = exponentAt < 0 ? roundTrip : roundTrip[..exponentAt];
        var exponent = exponentAt < 0 ? 0 : int.Parse(roundTrip.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var integerPart = point < 0 ? mantissa : mantissa[..point];
        var fractionPart = point < 0 ? "" : mantissa[(point + 1)..];

        // value = 0.digits × 10^n
        var digits = (integerPart + fractionPart).TrimStart('0');
        var leadingZeros = (integerPart + fractionPart).Length - digits.Length;
        var n = integerPart.Length - leadingZeros + exponent;
        digits = digits.TrimEnd('0');
        var k = digits.Length;

        var text = new StringBuilder();
        if (value < 0)
        {
            text.Append('-');
        }

        if (k <= n && n <= 21)
        {
            text.Append(digits).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            text.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            text.Append("0.").Append('0', -n).Append(digits);
        }
        else
        {
            text.Append(digits[0]);
            if (k > 1)
            {
                text.Append('.').Append(digits, 1, k - 1);
            }

            var e = n - 1;
            text.Append('e').Append(e < 0 ? '-' : '+').Append(Math.Abs(e).ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private static int CountDigits(string text, int from)
    {
        var count = 0;
        while (from + count < text.Length && char.IsAsciiDigit(text[from + count]))
        {
            count++;
        }

        return count;
    }

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };
}
