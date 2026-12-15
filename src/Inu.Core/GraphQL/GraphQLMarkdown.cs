using System.Text;

namespace Inu.Core.GraphQL;

/// <summary>
/// A schema description as the docs pane shows it (M32): GraphQL descriptions are CommonMark by the
/// spec (§3.2), so their emphasis, code, and links are rendered as text styles, and anything else
/// is left readable as written. There's no HTML renderer (CLAUDE.md's guardrails): this is the
/// small inline part of Markdown that descriptions use, read to spans the pane draws itself.
/// </summary>
public static class GraphQLMarkdown
{
    /// <summary>
    /// The description as spans. Lines wrapped by hand in an SDL block string are joined, as Markdown
    /// joins them; a blank line stays a paragraph break; a list item, heading, quote, or indented
    /// line keeps its own line; a fenced code block is kept exactly as written.
    /// </summary>
    public static IReadOnlyList<GraphQLDocsSpan> Spans(string? text)
    {
        var spans = new List<GraphQLDocsSpan>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return spans;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim('\n').Split('\n');
        var paragraph = new StringBuilder();
        var fence = (string?)null;
        var code = new StringBuilder();
        var pendingBreak = "";

        void Flush()
        {
            if (paragraph.Length > 0)
            {
                Add(spans, pendingBreak, GraphQLDocsSpanKind.Text);
                Inline(spans, paragraph.ToString());
                paragraph.Clear();
                pendingBreak = "\n";
            }
        }

        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal))
                {
                    Add(spans, pendingBreak, GraphQLDocsSpanKind.Text);
                    Add(spans, code.ToString().TrimEnd('\n'), GraphQLDocsSpanKind.Code);
                    code.Clear();
                    fence = null;
                    pendingBreak = "\n";
                }
                else
                {
                    code.Append(line).Append('\n');
                }

                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                fence = trimmed[..3];
                continue;
            }

            if (trimmed.Length == 0)
            {
                Flush();
                pendingBreak = spans.Count == 0 ? "" : "\n\n";
                continue;
            }

            if (paragraph.Length > 0 && !StartsBlock(line))
            {
                // A soft line break: Markdown reads it as a space.
                paragraph.Append(' ').Append(trimmed);
                continue;
            }

            Flush();
            if (pendingBreak.Length == 0 && spans.Count > 0)
            {
                pendingBreak = "\n";
            }

            paragraph.Append(StartsBlock(line) ? line.TrimEnd() : trimmed);
        }

        if (fence is not null)
        {
            // An unclosed fence is code to the end, as CommonMark reads it.
            Flush();
            Add(spans, pendingBreak, GraphQLDocsSpanKind.Text);
            Add(spans, code.ToString().TrimEnd('\n'), GraphQLDocsSpanKind.Code);
        }
        else
        {
            Flush();
        }

        return spans;
    }

    /// <summary>A line that starts a block of its own: a list item, a heading, a quote, a table row, or an indented line.</summary>
    private static bool StartsBlock(string line)
    {
        if (line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t'))
        {
            return true;
        }

        var t = line.TrimStart();
        if (t.Length >= 2 && t[0] is '-' or '*' or '+' && t[1] == ' ')
        {
            return true;
        }

        if (t.StartsWith('#') || t.StartsWith('>') || t.StartsWith('|'))
        {
            return true;
        }

        var digits = 0;
        while (digits < t.Length && char.IsAsciiDigit(t[digits]))
        {
            digits++;
        }

        return digits > 0 && digits + 1 < t.Length && t[digits] is '.' or ')' && t[digits + 1] == ' ';
    }

    /// <summary>Emphasis, strong emphasis, code, links, autolinks, and bare web addresses in one paragraph.</summary>
    private static void Inline(List<GraphQLDocsSpan> spans, string text)
    {
        var plain = new StringBuilder();
        var i = 0;

        void Plain()
        {
            Add(spans, plain.ToString(), GraphQLDocsSpanKind.Text);
            plain.Clear();
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && Escapable(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var run = Run(text, i, '`');
                var close = text.IndexOf(new string('`', run), i + run, StringComparison.Ordinal);
                while (close > 0 && close + run < text.Length && text[close + run] == '`')
                {
                    close = text.IndexOf(new string('`', run), close + run + 1, StringComparison.Ordinal);
                }

                if (close > 0)
                {
                    Plain();
                    var content = text[(i + run)..close];
                    if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.Trim().Length > 0)
                    {
                        content = content[1..^1];
                    }

                    Add(spans, content, GraphQLDocsSpanKind.Code);
                    i = close + run;
                    continue;
                }

                plain.Append(text, i, run);
                i += run;
                continue;
            }

            if (c is '*' or '_' && Emphasis(text, i) is { } emphasis)
            {
                Plain();
                Add(spans, emphasis.Content, emphasis.Strong ? GraphQLDocsSpanKind.Strong : GraphQLDocsSpanKind.Emphasis);
                i = emphasis.End;
                continue;
            }

            if (c == '[' && Link(text, i) is { } link)
            {
                Plain();
                if (WebAddress(link.Url))
                {
                    spans.Add(new GraphQLDocsSpan(link.Label, GraphQLDocsSpanKind.WebLink, Url: link.Url));
                }
                else
                {
                    // Not a web address (a relative path, javascript:, file:): kept as written, never opened.
                    Add(spans, text[i..link.End], GraphQLDocsSpanKind.Text);
                }

                i = link.End;
                continue;
            }

            if (c == '<' && text.IndexOf('>', i) is var gt and > 0 && WebAddress(text[(i + 1)..gt]) && !text[(i + 1)..gt].Any(char.IsWhiteSpace))
            {
                Plain();
                var url = text[(i + 1)..gt];
                spans.Add(new GraphQLDocsSpan(url, GraphQLDocsSpanKind.WebLink, Url: url));
                i = gt + 1;
                continue;
            }

            if ((c is 'h' or 'H') && (i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1])) && BareUrl(text, i) is { } bare)
            {
                Plain();
                spans.Add(new GraphQLDocsSpan(bare, GraphQLDocsSpanKind.WebLink, Url: bare));
                i += bare.Length;
                continue;
            }

            plain.Append(c);
            i++;
        }

        Plain();
    }

    /// <summary>ASCII punctuation, which a backslash makes plain, as CommonMark reads it.</summary>
    private static bool Escapable(char c) => c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c));

    private static int Run(string text, int at, char c)
    {
        var n = 0;
        while (at + n < text.Length && text[at + n] == c)
        {
            n++;
        }

        return n;
    }

    /// <summary>
    /// <c>*x*</c>, <c>_x_</c>, <c>**x**</c>, or <c>__x__</c>: an opener followed by something other
    /// than a space, and its closer preceded by one. An underscore inside a word (<c>snake_case</c>)
    /// opens and closes nothing, as CommonMark reads it.
    /// </summary>
    private static (string Content, bool Strong, int End)? Emphasis(string text, int at)
    {
        var c = text[at];
        var run = Math.Min(Run(text, at, c), 2);
        if (Run(text, at, c) > 2)
        {
            return null;
        }

        var start = at + run;
        if (start >= text.Length || char.IsWhiteSpace(text[start]))
        {
            return null;
        }

        if (c == '_' && at > 0 && char.IsLetterOrDigit(text[at - 1]))
        {
            return null;
        }

        var marker = new string(c, run);
        for (var close = text.IndexOf(marker, start, StringComparison.Ordinal); close > start; close = text.IndexOf(marker, close + 1, StringComparison.Ordinal))
        {
            if (char.IsWhiteSpace(text[close - 1]) || (run == 1 && close + 1 < text.Length && text[close + 1] == c))
            {
                continue;
            }

            var end = close + run;
            if (c == '_' && end < text.Length && char.IsLetterOrDigit(text[end]))
            {
                continue;
            }

            return (text[start..close], run == 2, end);
        }

        return null;
    }

    /// <summary><c>[label](url)</c>, with an optional <c>"title"</c> after the address, which isn't shown.</summary>
    private static (string Label, string Url, int End)? Link(string text, int at)
    {
        var depth = 0;
        var close = -1;
        for (var j = at + 1; j < text.Length; j++)
        {
            if (text[j] == '[')
            {
                depth++;
            }
            else if (text[j] == ']')
            {
                if (depth == 0)
                {
                    close = j;
                    break;
                }

                depth--;
            }
        }

        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(')
        {
            return null;
        }

        var end = text.IndexOf(')', close + 2);
        if (end < 0)
        {
            return null;
        }

        var target = text[(close + 2)..end].Trim();
        var space = target.IndexOfAny([' ', '\t']);
        var url = (space < 0 ? target : target[..space]).Trim('<', '>');
        return url.Length == 0 ? null : (text[(at + 1)..close], url, end + 1);
    }

    /// <summary>A bare <c>http://</c> or <c>https://</c> address, without the punctuation that ends a sentence after it.</summary>
    private static string? BareUrl(string text, int at)
    {
        var rest = text.AsSpan(at);
        if (!rest.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !rest.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var end = at;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '"'))
        {
            end++;
        }

        while (end > at && text[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or ')' or ']')
        {
            // A closing parenthesis belongs to the address only when it opened one, as in Wikipedia's.
            if (text[end - 1] == ')' && text.AsSpan(at, end - at).Count('(') >= text.AsSpan(at, end - at).Count(')'))
            {
                break;
            }

            end--;
        }

        var url = text[at..end];
        return WebAddress(url) ? url : null;
    }

    /// <summary>
    /// An absolute <c>http</c> or <c>https</c> address with a host: the only links the pane opens,
    /// in the system browser, when clicked. Anything else in a schema (a <c>file:</c> path, a
    /// <c>javascript:</c> URL) is shown as written and never opened.
    /// </summary>
    public static bool WebAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0;

    private static void Add(List<GraphQLDocsSpan> spans, string text, GraphQLDocsSpanKind kind)
    {
        if (text.Length == 0)
        {
            return;
        }

        // Neighbouring plain text is one span, so a row is as few runs as it can be.
        if (kind == GraphQLDocsSpanKind.Text && spans.Count > 0 && spans[^1] is { Kind: GraphQLDocsSpanKind.Text, Target: null, Url: null } last)
        {
            spans[^1] = last with { Text = last.Text + text };
            return;
        }

        spans.Add(new GraphQLDocsSpan(text, kind));
    }
}
