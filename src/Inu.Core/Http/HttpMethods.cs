using System.Buffers;
using System.Globalization;

namespace Inu.Core.Http;

/// <summary>
/// What a method name may be. RFC 9110 §9 makes a method any token, case-sensitive, so <c>PURGE</c>
/// and <c>PROPFIND</c> are as sendable as <c>GET</c>, and <c>get</c> is not <c>GET</c>. Both front
/// ends send whatever token they're given, exactly as written (decision 141).
/// </summary>
public static class HttpMethods
{
    /// <summary>RFC 9110's token characters besides letters and digits (§5.6.2, <c>tchar</c>).</summary>
    public const string TokenSymbols = "!#$%&'*+-.^_`|~";

    private static readonly SearchValues<char> TokenCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789" + TokenSymbols);

    /// <summary>
    /// RFC 9110's methods (§9.3) and PATCH (RFC 5789), in the order the window lists them: the
    /// everyday ones first, as API clients list them. The engine writes each as it writes any token
    /// (CONNECT's request target too, as curl's <c>-X CONNECT</c> does).
    /// </summary>
    public static IReadOnlyList<string> Standard { get; } = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE", "CONNECT"];

    /// <summary>Whether <paramref name="method"/> is one of <see cref="Standard"/>, case included: <c>get</c> isn't.</summary>
    public static bool IsStandard(string method) => Standard.Contains(method, StringComparer.Ordinal);

    /// <summary>Whether <paramref name="value"/> is a non-empty RFC 9110 token, so it can be sent as a method.</summary>
    public static bool IsToken(string value) =>
        value.Length > 0 && value.AsSpan().IndexOfAnyExcept(TokenCharacters) < 0;

    /// <summary>
    /// Why <paramref name="method"/> can't be sent as a method, naming the first character that
    /// isn't allowed, or <c>null</c> when it can.
    /// </summary>
    public static string? Problem(string method)
    {
        if (method.Length == 0)
        {
            return "Type the method's name, such as PURGE or PROPFIND.";
        }

        var bad = method.AsSpan().IndexOfAnyExcept(TokenCharacters);
        return bad < 0
            ? null
            : $"A method can't contain {Describe(method, bad)}. Use only letters, digits, and {TokenSymbols} (an HTTP token, RFC 9110).";
    }

    /// <summary>
    /// A note for a method that is a standard one in another case, such as <c>get</c>: it's sent as
    /// written, and a server may not read it as the standard one. <c>null</c> for anything else.
    /// </summary>
    public static string? CaseNote(string method)
    {
        var standard = Standard.FirstOrDefault(m => string.Equals(m, method, StringComparison.OrdinalIgnoreCase));
        return standard is null || string.Equals(standard, method, StringComparison.Ordinal)
            ? null
            : $"Sent as written: methods are case-sensitive, so a server may not read {method} as {standard}.";
    }

    private static string Describe(string text, int index)
    {
        var c = text[index];
        if (c == ' ')
        {
            return "a space";
        }

        if (c == '\t')
        {
            return "a tab";
        }

        if (char.IsControl(c))
        {
            return string.Create(CultureInfo.InvariantCulture, $"a control character (U+{(int)c:X4})");
        }

        // A character outside the BMP is two chars; name it whole.
        var length = char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;
        return $"'{text.Substring(index, length)}'";
    }
}
