using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Inu.Core.Import;

/// <summary>
/// JavaScript's view of a JSON value, for reading an export as Bruno's importer, which is
/// JavaScript, reads it: what's truthy, what <c>String()</c> and <c>JSON.stringify</c> make of a
/// value, and the importer's <c>ensureString</c>.
/// </summary>
internal static class JsValues
{
    /// <summary>A property of an object, or <c>null</c> (JavaScript's <c>undefined</c>) when it isn't one or hasn't it.</summary>
    public static JsonElement? Get(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) ? value : null;

    /// <summary><c>value == null</c>: missing, or JSON's <c>null</c>.</summary>
    public static bool IsNullish(JsonElement? value) => value is null || value.Value.ValueKind == JsonValueKind.Null;

    /// <summary>JavaScript's truthiness.</summary>
    public static bool IsTruthy(JsonElement? value) => value?.ValueKind switch
    {
        null or JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
        JsonValueKind.String => value.Value.GetString()!.Length > 0,
        JsonValueKind.Number => value.Value.GetDouble() is var d && d != 0 && !double.IsNaN(d),
        _ => true,
    };

    /// <summary>A string, or <c>null</c> when it isn't one.</summary>
    public static string? AsString(JsonElement? value) => value is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

    /// <summary>
    /// The importer's <c>ensureString</c>: <paramref name="fallback"/> for <c>null</c>, missing, or
    /// <c>""</c>; a string as it is; an object or array as <c>JSON.stringify</c> writes it; anything
    /// else as <c>String()</c> writes it.
    /// </summary>
    public static string? EnsureString(JsonElement? value, string? fallback = "")
    {
        if (IsNullish(value) || value!.Value.ValueKind == JsonValueKind.String && value.Value.GetString()!.Length == 0)
        {
            return fallback;
        }

        return value.Value.ValueKind switch
        {
            JsonValueKind.String => value.Value.GetString(),
            JsonValueKind.Object or JsonValueKind.Array => Stringify(value.Value),
            _ => ToJsString(value.Value),
        };
    }

    /// <summary><c>String(value)</c> for a JSON scalar.</summary>
    public static string ToJsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        JsonValueKind.Number => NumberToString(value.GetDouble()),
        _ => Stringify(value),
    };

    /// <summary><c>JSON.stringify(value)</c>: compact, keys in their order, strings escaped as JavaScript escapes them.</summary>
    public static string Stringify(JsonElement value)
    {
        var text = new StringBuilder();
        Write(text, value);
        return text.ToString();
    }

    /// <summary><c>JSON.stringify(text)</c> for a string.</summary>
    public static string StringifyText(string value)
    {
        var text = new StringBuilder();
        Quote(text, value);
        return text.ToString();
    }

    /// <summary><c>JSON.stringify(value, null, 2)</c>: two spaces an element, <c>{}</c> and <c>[]</c> for an empty one.</summary>
    public static string StringifyIndented(JsonElement value)
    {
        var text = new StringBuilder();
        WriteIndented(text, value, "");
        return text.ToString();
    }

    /// <summary>
    /// An object's own properties in JavaScript's order (<see cref="OrderKeys"/>), with a key written
    /// twice holding its last value, as <c>JSON.parse</c> makes it.
    /// </summary>
    public static List<(string Key, JsonElement Value)> Entries(JsonElement value)
    {
        var byKey = new OrderedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            byKey[property.Name] = property.Value;
        }

        return [.. OrderKeys(byKey.Keys).Select(key => (key, byKey[key]))];
    }

    /// <summary>
    /// The order JavaScript gives an object's keys: the array-index ones (<c>0</c> to <c>4294967294</c>)
    /// ascending first, then the rest in the order they were added.
    /// </summary>
    public static IReadOnlyList<string> OrderKeys(IEnumerable<string> keys)
    {
        var all = keys.ToList();
        return [.. all.Where(IsArrayIndex).OrderBy(key => uint.Parse(key, CultureInfo.InvariantCulture)), .. all.Where(key => !IsArrayIndex(key))];
    }

    private static bool IsArrayIndex(string key) =>
        key.Length is > 0 and <= 10 && key.All(char.IsAsciiDigit) && (key == "0" || key[0] != '0')
        && uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < uint.MaxValue;

    /// <summary>JavaScript's <c>String.prototype.trim()</c>: the white space and line terminators it strips.</summary>
    public static string Trim(string text) => text.Trim('\t', '\v', '\f', ' ', '\u00a0', '\ufeff', '\n', '\r', '\u2028', '\u2029', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u202f', '\u205f', '\u3000');

    private static void WriteIndented(StringBuilder text, JsonElement value, string indent)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var entries = Entries(value);
                if (entries.Count == 0)
                {
                    text.Append("{}");
                    break;
                }

                text.Append("{\n");
                for (var i = 0; i < entries.Count; i++)
                {
                    text.Append(indent).Append("  ");
                    Quote(text, entries[i].Key);
                    text.Append(": ");
                    WriteIndented(text, entries[i].Value, indent + "  ");
                    text.Append(i < entries.Count - 1 ? ",\n" : "\n");
                }

                text.Append(indent).Append('}');
                break;
            case JsonValueKind.Array:
                var items = value.EnumerateArray().ToList();
                if (items.Count == 0)
                {
                    text.Append("[]");
                    break;
                }

                text.Append("[\n");
                for (var i = 0; i < items.Count; i++)
                {
                    text.Append(indent).Append("  ");
                    WriteIndented(text, items[i], indent + "  ");
                    text.Append(i < items.Count - 1 ? ",\n" : "\n");
                }

                text.Append(indent).Append(']');
                break;
            default:
                Write(text, value);
                break;
        }
    }

    private static void Write(StringBuilder text, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                text.Append('{');
                var first = true;
                foreach (var property in value.EnumerateObject())
                {
                    text.Append(first ? "" : ",");
                    first = false;
                    Quote(text, property.Name);
                    text.Append(':');
                    Write(text, property.Value);
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    text.Append(index++ == 0 ? "" : ",");
                    Write(text, item);
                }

                text.Append(']');
                break;
            case JsonValueKind.String:
                Quote(text, value.GetString()!);
                break;
            case JsonValueKind.Number:
                var number = value.GetDouble();
                text.Append(double.IsFinite(number) ? NumberToString(number) : "null");
                break;
            default:
                text.Append(ToJsString(value));
                break;
        }
    }

    private static void Quote(StringBuilder text, string value)
    {
        text.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                default:
                    var lone = char.IsHighSurrogate(c) ? i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]) : char.IsLowSurrogate(c) && (i == 0 || !char.IsHighSurrogate(value[i - 1]));
                    if (c < 0x20 || lone)
                    {
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        text.Append(c);
                    }

                    break;
            }
        }

        text.Append('"');
    }

    /// <summary>
    /// <c>Number.prototype.toString()</c>: the shortest digits that read back as the same number,
    /// written without an exponent from 1e-7 up to (not including) 1e21, and as <c>1e+21</c> outside.
    /// </summary>
    public static string NumberToString(double value)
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

        // "R" is the shortest round-trip form, plain or as d.dddE+xx; only its digits and exponent are used.
        var shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var digits = new StringBuilder();
        int exponent; // the position of the decimal point after the first digit: value = 0.d1d2… × 10^exponent
        var e = shortest.IndexOfAny(['E', 'e']);
        var mantissa = e < 0 ? shortest : shortest[..e];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        var integerPart = point < 0 ? mantissa : mantissa[..point];
        var fraction = point < 0 ? "" : mantissa[(point + 1)..];
        var all = (integerPart + fraction).TrimStart('0');
        var leadingZeros = (integerPart + fraction).Length - all.Length;
        exponent = integerPart.Length - leadingZeros + (e < 0 ? 0 : int.Parse(shortest[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        digits.Append(all.TrimEnd('0'));

        var k = digits.Length;
        var n = exponent;
        var result = new StringBuilder(value < 0 ? "-" : "");
        var d = digits.ToString();
        if (k <= n && n <= 21)
        {
            result.Append(d).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            result.Append(d[..n]).Append('.').Append(d[n..]);
        }
        else if (-6 < n && n <= 0)
        {
            result.Append("0.").Append('0', -n).Append(d);
        }
        else
        {
            result.Append(d[0]);
            if (k > 1)
            {
                result.Append('.').Append(d[1..]);
            }

            result.Append('e').Append(n - 1 >= 0 ? "+" : "-").Append(Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture));
        }

        return result.ToString();
    }
}
