using System.Text.RegularExpressions;

namespace Inu.Core.Collections;

/// <summary>
/// A collection's <c>.env</c> file, read as <c>dotenv</c> 16's <c>parse</c> reads it, which is what
/// Bruno fills <c>{{process.env.NAME}}</c> from, over the environment it runs in (decision 123).
/// </summary>
public static partial class DotEnv
{
    public const string FileName = ".env";

    /// <summary>
    /// Each <c>NAME=value</c> (or <c>NAME: value</c>, an <c>export</c> before it allowed), the last
    /// of a name winning. A value in quotes loses them, and keeps its line breaks; in double
    /// quotes, <c>\n</c> and <c>\r</c> become line breaks. Otherwise it ends at a <c>#</c> and is trimmed.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (Match match in Line().Matches(lines))
        {
            var value = match.Groups[2].Value.Trim();
            var quote = value.Length > 0 ? value[0] : '\0';
            if (value.Length >= 2 && quote is '\'' or '"' or '`' && value[^1] == quote)
            {
                value = value[1..^1];
            }

            if (quote == '"')
            {
                value = value.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\r", "\r", StringComparison.Ordinal);
            }

            values[match.Groups[1].Value] = value;
        }

        return values;
    }

    // dotenv 16's LINE, with JavaScript's ASCII \w spelled out; .NET's \s and multiline ^ and $ are JavaScript's.
    [GeneratedRegex("""^\s*(?:export\s+)?([A-Za-z0-9_.-]+)(?:\s*=\s*?|:\s+?)(\s*'(?:\\'|[^'])*'|\s*"(?:\\"|[^"])*"|\s*`(?:\\`|[^`])*`|[^#\r\n]+)?\s*(?:#.*)?$""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Line();
}
