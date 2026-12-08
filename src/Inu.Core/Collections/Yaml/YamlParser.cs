using System.Globalization;
using System.Text;

namespace Inu.Core.Collections.Yaml;

/// <summary>
/// A hand-written reader for the YAML that collection files use (decision 43): block and flow
/// mappings and sequences, plain, quoted, and block scalars, and comments, with every node's
/// position in the source kept. Anchors, aliases, tags, complex keys, directives, and files with
/// more than one document are refused with a located error, as is anything malformed; nothing
/// throws. Bruno's own writer never produces any of those.
/// </summary>
public static class YamlParser
{
    /// <summary>Deeper than this is refused rather than risking the stack on a hostile file.</summary>
    public const int MaxDepth = 256;

    public static YamlParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reader = new Reader(text);
        try
        {
            return new YamlParseResult(reader.ParseDocument(), null);
        }
        catch (YamlSyntaxException e)
        {
            return new YamlParseResult(null, e.Error);
        }
    }

    private sealed class YamlSyntaxException(YamlError error) : Exception(error.Message)
    {
        public YamlError Error { get; } = error;
    }

    private sealed class Reader
    {
        private readonly string _s;
        private readonly List<int> _lineStarts = [0];
        private int _pos;
        private int _depth;

        public Reader(string text)
        {
            _s = text;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
                {
                    _lineStarts.Add(i + 1);
                }
            }
        }

        public YamlDocument ParseDocument()
        {
            if (_s.Length > 0 && _s[0] == '\uFEFF')
            {
                _pos = 1;
            }

            SkipBlankLines();
            if (Peek() == '%')
            {
                throw Error(_pos, "YAML directives (lines starting with %) aren't supported in collection files. Remove the line.");
            }

            if (AtDocumentMarker('-'))
            {
                _pos += 3;
                SkipInlineSpace();
                SkipComment();
                SkipBlankLines();
            }

            YamlNode root;
            if (AtEnd || AtDocumentMarker('.'))
            {
                root = new YamlScalar(Mark(_pos), _pos, "", YamlScalarStyle.Plain);
            }
            else
            {
                // An indented top level is legal YAML: its column is the root's indentation.
                root = ParseBlockNode(-1);
            }

            SkipBlankLines();
            if (AtDocumentMarker('.'))
            {
                _pos += 3;
                SkipInlineSpace();
                SkipComment();
                SkipBlankLines();
            }

            if (!AtEnd)
            {
                throw AtDocumentMarker('-')
                    ? Error(_pos, "This file holds more than one YAML document (a second ---). A collection file has one.")
                    : Error(_pos, "Unexpected text here. Check its indentation against the lines above.");
            }

            return new YamlDocument(_s, root);
        }

        private bool AtEnd => _pos >= _s.Length;

        private char Peek(int ahead = 0) => _pos + ahead < _s.Length ? _s[_pos + ahead] : '\0';

        private bool IsBreakAt(int at) => at < _s.Length && (_s[at] == '\n' || _s[at] == '\r');

        private bool IsBlankAt(int at) => at >= _s.Length || _s[at] is ' ' or '\t' or '\n' or '\r';

        private bool AtLineEnd(int at) => at >= _s.Length || IsBreakAt(at);

        private int BreakLength(int at) =>
            at >= _s.Length ? 0 : _s[at] == '\r' ? (at + 1 < _s.Length && _s[at + 1] == '\n' ? 2 : 1) : _s[at] == '\n' ? 1 : 0;

        private int LineIndex(int offset)
        {
            var index = _lineStarts.BinarySearch(offset);
            return index >= 0 ? index : ~index - 1;
        }

        private int Column(int offset) => offset - _lineStarts[LineIndex(offset)];

        private YamlMark Mark(int offset)
        {
            var line = LineIndex(offset);
            return new YamlMark(offset, line + 1, offset - _lineStarts[line] + 1);
        }

        private YamlSyntaxException Error(int offset, string message)
        {
            var mark = Mark(Math.Min(offset, _s.Length));
            return new YamlSyntaxException(new YamlError(mark.Line, mark.Column, message));
        }

        private bool AtDocumentMarker(char c) =>
            Column(_pos) == 0 && _pos + 2 < _s.Length && Peek() == c && Peek(1) == c && Peek(2) == c && IsBlankAt(_pos + 3);

        private void SkipInlineSpace()
        {
            while (_pos < _s.Length && _s[_pos] is ' ' or '\t')
            {
                _pos++;
            }
        }

        private void SkipComment()
        {
            if (Peek() == '#')
            {
                while (!AtLineEnd(_pos))
                {
                    _pos++;
                }
            }
        }

        /// <summary>
        /// Moves past blank and comment-only lines to the first character of the next line with
        /// content, or to the end. Tabs can't indent block content in YAML; a tab before content is an error.
        /// </summary>
        private void SkipBlankLines()
        {
            while (true)
            {
                SkipInlineSpace();
                SkipComment();
                var length = BreakLength(_pos);
                if (length == 0)
                {
                    return;
                }

                _pos += length;
                while (_pos < _s.Length && _s[_pos] == ' ')
                {
                    _pos++;
                }

                if (Peek() == '\t')
                {
                    var after = _pos;
                    while (after < _s.Length && _s[after] is ' ' or '\t')
                    {
                        after++;
                    }

                    if (!AtLineEnd(after) && _s[after] != '#')
                    {
                        throw Error(_pos, "A tab indents this line. YAML indents with spaces only; replace the tab with spaces.");
                    }
                }

                if (!AtLineEnd(_pos) && Peek() != '#' && Peek() != '\t')
                {
                    return;
                }
            }
        }

        /// <summary>After a value on a line: only spaces and a comment may follow before the line ends.</summary>
        private void ExpectLineEnd()
        {
            var before = _pos;
            SkipInlineSpace();
            if (Peek() == '#')
            {
                if (_pos == before && before > 0 && !IsBlankAt(before - 1))
                {
                    throw Error(_pos, "A # right after a value starts no comment here. Put a space before it, or quote the value.");
                }

                SkipComment();
            }

            if (!AtLineEnd(_pos))
            {
                throw Peek() == ':'
                    ? Error(_pos, "A second ': ' on this line. Quote a value that contains ': '.")
                    : Error(_pos, "Unexpected text after this value. Quote the whole value, or move the rest to its own line.");
            }
        }

        private void Enter(int at)
        {
            if (++_depth > MaxDepth)
            {
                throw Error(at, $"Nested more than {MaxDepth} levels deep, which INU doesn't read.");
            }
        }

        /// <summary>
        /// A node whose first character is at <see cref="_pos"/>, inside a block whose indentation is
        /// <paramref name="parentIndent"/>. Its own indentation is its column.
        /// </summary>
        private YamlNode ParseBlockNode(int parentIndent)
        {
            Enter(_pos);
            try
            {
                var c = Peek();
                if (c == '-' && IsBlankAt(_pos + 1))
                {
                    return ParseBlockSequence(Column(_pos));
                }

                if (LooksLikeKey())
                {
                    return ParseBlockMapping(Column(_pos));
                }

                return ParseInlineValue(parentIndent);
            }
            finally
            {
                _depth--;
            }
        }

        /// <summary>Whether a <c>key:</c> starts at <see cref="_pos"/>, without moving.</summary>
        private bool LooksLikeKey()
        {
            var start = _pos;
            try
            {
                var c = Peek();
                if (c == '?' && IsBlankAt(_pos + 1))
                {
                    return true;
                }

                if (c is '"' or '\'')
                {
                    _ = ParseQuoted();
                    if (IsBreakAt(_pos) || AtEnd)
                    {
                        return false;
                    }

                    SkipInlineSpace();
                    // A quoted key may be followed by its colon directly, as in JSON.
                    return Peek() == ':';
                }

                if (c is '[' or '{' or '|' or '>' or '#' or '\0' || IsBreakAt(_pos))
                {
                    return false;
                }

                while (!AtLineEnd(_pos))
                {
                    if (Peek() == ':' && IsBlankAt(_pos + 1))
                    {
                        return true;
                    }

                    if (Peek() == '#' && _pos > start && _s[_pos - 1] is ' ' or '\t')
                    {
                        return false;
                    }

                    _pos++;
                }

                return false;
            }
            catch (YamlSyntaxException)
            {
                return false;
            }
            finally
            {
                _pos = start;
            }
        }

        private YamlMapping ParseBlockMapping(int indent)
        {
            var mapping = new YamlMapping(Mark(_pos), _pos, isFlow: false);
            while (true)
            {
                if (Peek() == '?' && IsBlankAt(_pos + 1))
                {
                    throw Error(_pos, "Complex keys (? key) aren't supported in collection files. Write the key as 'key: value'.");
                }

                if (Peek() == '-' && IsBlankAt(_pos + 1))
                {
                    throw Error(_pos, "A list item where a 'key: value' was expected. Indent the list under its key.");
                }

                var key = ParseKey();
                if (mapping.Find(key.Value) is not null)
                {
                    throw Error(key.Start.Offset, $"The key '{key.Value}' appears twice here. YAML allows each key once in a mapping; remove one.");
                }

                // Past the colon.
                _pos++;
                var value = ParseMappingValue(indent);
                mapping.Add(new YamlEntry(key, value));
                mapping.EndOffset = Math.Max(value.EndOffset, key.EndOffset);

                SkipBlankLines();
                if (AtEnd || AtDocumentMarker('-') || AtDocumentMarker('.'))
                {
                    return mapping;
                }

                var column = Column(_pos);
                if (column < indent)
                {
                    return mapping;
                }

                if (column > indent)
                {
                    throw Error(_pos, "This line is indented more than the keys above it, but doesn't belong to any of them. Line it up with its siblings.");
                }

                if (Peek() == '-' && IsBlankAt(_pos + 1))
                {
                    // A sequence at a parent's level: the parent decides.
                    return mapping;
                }

                if (!LooksLikeKey())
                {
                    throw Error(_pos, "Expected 'key: value' here, lined up with the keys above.");
                }
            }
        }

        /// <summary>A key, leaving <see cref="_pos"/> on its colon.</summary>
        private YamlScalar ParseKey()
        {
            var start = _pos;
            if (Peek() is '"' or '\'')
            {
                var quoted = ParseQuoted();
                SkipInlineSpace();
                if (Peek() != ':')
                {
                    throw Error(_pos, "Expected ':' after this key.");
                }

                return quoted;
            }

            if (Peek() is '&' or '*' or '!')
            {
                throw Unsupported(_pos);
            }

            while (!(Peek() == ':' && IsBlankAt(_pos + 1)))
            {
                if (AtLineEnd(_pos))
                {
                    throw Error(start, "Expected 'key: value' here.");
                }

                _pos++;
            }

            var end = _pos;
            while (end > start && _s[end - 1] is ' ' or '\t')
            {
                end--;
            }

            return new YamlScalar(Mark(start), end, _s[start..end], YamlScalarStyle.Plain);
        }

        /// <summary>What follows a key's colon: on the same line, on the lines below, or nothing.</summary>
        private YamlNode ParseMappingValue(int indent)
        {
            var afterColon = _pos;
            SkipInlineSpace();
            if (Peek() == '#' && _pos == afterColon)
            {
                throw Error(_pos, "A # right after ':' starts no comment. Put a space before it.");
            }

            SkipComment();
            if (!AtLineEnd(_pos))
            {
                if (Peek() == '-' && IsBlankAt(_pos + 1))
                {
                    throw Error(_pos, "A list can't start on the same line as its key. Move '- ' to the next line, indented.");
                }

                Enter(_pos);
                try
                {
                    return ParseInlineValue(indent);
                }
                finally
                {
                    _depth--;
                }
            }

            var empty = new YamlScalar(Mark(afterColon), afterColon, "", YamlScalarStyle.Plain);
            var lineEnd = _pos;
            SkipBlankLines();
            if (AtEnd || AtDocumentMarker('-') || AtDocumentMarker('.'))
            {
                _pos = lineEnd;
                return empty;
            }

            var column = Column(_pos);
            if (column > indent || (column == indent && Peek() == '-' && IsBlankAt(_pos + 1)))
            {
                return ParseBlockNode(indent);
            }

            _pos = lineEnd;
            return empty;
        }

        private YamlSequence ParseBlockSequence(int indent)
        {
            var sequence = new YamlSequence(Mark(_pos), _pos, isFlow: false);
            while (true)
            {
                var dash = _pos;
                _pos++;
                var afterDash = _pos;
                SkipInlineSpace();
                if (Peek() == '#' && _pos == afterDash)
                {
                    throw Error(_pos, "A # right after '-' starts no comment. Put a space before it.");
                }

                SkipComment();
                YamlNode item;
                if (AtLineEnd(_pos))
                {
                    var lineEnd = _pos;
                    SkipBlankLines();
                    if (!AtEnd && Column(_pos) > indent && !AtDocumentMarker('-') && !AtDocumentMarker('.'))
                    {
                        item = ParseBlockNode(indent);
                    }
                    else
                    {
                        _pos = lineEnd;
                        item = new YamlScalar(Mark(dash + 1), dash + 1, "", YamlScalarStyle.Plain);
                    }
                }
                else
                {
                    item = ParseBlockNode(indent);
                }

                sequence.Add(item);
                sequence.EndOffset = item.EndOffset;

                SkipBlankLines();
                if (AtEnd || AtDocumentMarker('-') || AtDocumentMarker('.'))
                {
                    return sequence;
                }

                var column = Column(_pos);
                if (column < indent || (column == indent && !(Peek() == '-' && IsBlankAt(_pos + 1))))
                {
                    return sequence;
                }

                if (column > indent)
                {
                    throw Error(_pos, "This line is indented more than the list above it, but doesn't belong to any item. Line it up with its siblings.");
                }
            }
        }

        /// <summary>A scalar or flow collection starting at <see cref="_pos"/>, in a block indented <paramref name="parentIndent"/>.</summary>
        private YamlNode ParseInlineValue(int parentIndent)
        {
            var c = Peek();
            switch (c)
            {
                case '|' or '>':
                    return ParseBlockScalar(parentIndent);
                case '[' or '{':
                    {
                        var flow = ParseFlow(parentIndent);
                        ExpectLineEnd();
                        return flow;
                    }

                case '"' or '\'':
                    {
                        var quoted = ParseQuoted();
                        ExpectLineEnd();
                        return quoted;
                    }

                case '&' or '*' or '!':
                    throw Unsupported(_pos);
                case '%' or '@' or '`':
                    throw Error(_pos, $"A value can't start with '{c}' unquoted. Put the value in quotes.");
                case ',' or ']' or '}':
                    throw Error(_pos, $"Unexpected '{c}'. Put the value in quotes if it starts with '{c}'.");
                default:
                    return ParsePlainBlock(parentIndent);
            }
        }

        private YamlSyntaxException Unsupported(int at) => Peek() switch
        {
            '&' => Error(at, "YAML anchors (&name) aren't supported in collection files. Write the value out in full."),
            '*' => Error(at, "A value starting with '*' reads as a YAML alias, which collection files don't use. Put the value in quotes, as in \"*/*\"."),
            _ => Error(at, "YAML tags (!tag) aren't supported in collection files. Remove the tag, or quote the value."),
        };

        /// <summary>
        /// A plain scalar in block context. It may continue on following lines indented more than
        /// <paramref name="parentIndent"/>; line breaks fold to spaces, and blank lines to newlines.
        /// </summary>
        private YamlScalar ParsePlainBlock(int parentIndent)
        {
            var start = _pos;
            var value = new StringBuilder();
            var end = ScanPlainLine(value);
            while (true)
            {
                // Look at the next line: a continuation if more indented, not a comment, and not a key.
                _pos = end;
                SkipInlineSpace();
                if (Peek() == '#' || !AtLineEnd(_pos))
                {
                    break;
                }

                var breaks = 0;
                var scan = _pos;
                var continuation = -1;
                while (true)
                {
                    var length = BreakLength(scan);
                    if (length == 0)
                    {
                        break;
                    }

                    scan += length;
                    breaks++;
                    var lineStart = scan;
                    while (scan < _s.Length && _s[scan] is ' ' or '\t')
                    {
                        scan++;
                    }

                    if (AtLineEnd(scan))
                    {
                        continue;
                    }

                    var indentOf = 0;
                    while (lineStart + indentOf < _s.Length && _s[lineStart + indentOf] == ' ')
                    {
                        indentOf++;
                    }

                    if (indentOf > parentIndent && _s[scan] != '#' && !IsDocumentMarkerAt(lineStart))
                    {
                        continuation = scan;
                    }

                    break;
                }

                if (continuation < 0)
                {
                    break;
                }

                _pos = continuation;
                if (LooksLikeKey())
                {
                    break;
                }

                if (breaks == 1)
                {
                    value.Append(' ');
                }
                else
                {
                    value.Append('\n', breaks - 1);
                }

                end = ScanPlainLine(value);
            }

            _pos = end;
            ExpectLineEnd();
            return new YamlScalar(Mark(start), end, value.ToString(), YamlScalarStyle.Plain);
        }

        private bool IsDocumentMarkerAt(int lineStart) =>
            lineStart + 2 < _s.Length
            && ((_s[lineStart] == '-' && _s[lineStart + 1] == '-' && _s[lineStart + 2] == '-')
                || (_s[lineStart] == '.' && _s[lineStart + 1] == '.' && _s[lineStart + 2] == '.'))
            && IsBlankAt(lineStart + 3);

        /// <summary>One line of a plain scalar from <see cref="_pos"/>: up to ': ', ' #', or the line's end, trailing spaces dropped.</summary>
        private int ScanPlainLine(StringBuilder value)
        {
            var start = _pos;
            while (!AtLineEnd(_pos))
            {
                if (Peek() == ':' && IsBlankAt(_pos + 1))
                {
                    break;
                }

                if (Peek() == '#' && _pos > start && _s[_pos - 1] is ' ' or '\t')
                {
                    break;
                }

                _pos++;
            }

            var end = _pos;
            while (end > start && _s[end - 1] is ' ' or '\t')
            {
                end--;
            }

            value.Append(_s, start, end - start);
            return end;
        }

        /// <summary>
        /// A single- or double-quoted scalar. Line breaks inside fold as in YAML: one break becomes a
        /// space, each further one a newline, and spaces around them go.
        /// </summary>
        private YamlScalar ParseQuoted()
        {
            var start = _pos;
            var quote = Peek();
            var isDouble = quote == '"';
            _pos++;
            var value = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                {
                    throw Error(start, $"This {(isDouble ? "double" : "single")}-quoted value is never closed. Add the closing {quote}.");
                }

                var c = Peek();
                if (c == quote)
                {
                    if (!isDouble && Peek(1) == '\'')
                    {
                        value.Append('\'');
                        _pos += 2;
                        continue;
                    }

                    _pos++;
                    break;
                }

                if (IsBreakAt(_pos))
                {
                    FoldQuotedBreak(value);
                    continue;
                }

                if (isDouble && c == '\\')
                {
                    ParseEscape(value);
                    continue;
                }

                if (c is ' ' or '\t')
                {
                    // Spaces before a line break are dropped by the fold.
                    var run = _pos;
                    while (run < _s.Length && _s[run] is ' ' or '\t')
                    {
                        run++;
                    }

                    if (IsBreakAt(run))
                    {
                        _pos = run;
                        continue;
                    }

                    value.Append(_s, _pos, run - _pos);
                    _pos = run;
                    continue;
                }

                value.Append(c);
                _pos++;
            }

            return new YamlScalar(Mark(start), _pos, value.ToString(), isDouble ? YamlScalarStyle.DoubleQuoted : YamlScalarStyle.SingleQuoted);
        }

        private void FoldQuotedBreak(StringBuilder value)
        {
            var breaks = 0;
            while (true)
            {
                var length = BreakLength(_pos);
                if (length == 0)
                {
                    break;
                }

                _pos += length;
                breaks++;
                while (_pos < _s.Length && _s[_pos] is ' ' or '\t')
                {
                    _pos++;
                }
            }

            if (AtDocumentMarker('-') || AtDocumentMarker('.'))
            {
                throw Error(_pos, "A document marker inside a quoted value. Close the quote before it.");
            }

            if (breaks == 1)
            {
                value.Append(' ');
            }
            else
            {
                value.Append('\n', breaks - 1);
            }
        }

        private void ParseEscape(StringBuilder value)
        {
            var at = _pos;
            _pos++;
            if (IsBreakAt(_pos))
            {
                // An escaped line break joins the lines with nothing between.
                _pos += BreakLength(_pos);
                while (_pos < _s.Length && _s[_pos] is ' ' or '\t')
                {
                    _pos++;
                }

                while (IsBreakAt(_pos))
                {
                    _pos += BreakLength(_pos);
                    value.Append('\n');
                    while (_pos < _s.Length && _s[_pos] is ' ' or '\t')
                    {
                        _pos++;
                    }
                }

                return;
            }

            var c = Peek();
            _pos++;
            switch (c)
            {
                case '0': value.Append('\0'); break;
                case 'a': value.Append('\a'); break;
                case 'b': value.Append('\b'); break;
                case 't' or '\t': value.Append('\t'); break;
                case 'n': value.Append('\n'); break;
                case 'v': value.Append('\v'); break;
                case 'f': value.Append('\f'); break;
                case 'r': value.Append('\r'); break;
                case 'e': value.Append('\u001b'); break;
                case ' ': value.Append(' '); break;
                case '"': value.Append('"'); break;
                case '/': value.Append('/'); break;
                case '\\': value.Append('\\'); break;
                case 'N': value.Append('\u0085'); break;
                case '_': value.Append('\u00a0'); break;
                case 'L': value.Append('\u2028'); break;
                case 'P': value.Append('\u2029'); break;
                case 'x': AppendCodePoint(value, at, 2); break;
                case 'u': AppendCodePoint(value, at, 4); break;
                case 'U': AppendCodePoint(value, at, 8); break;
                default:
                    throw Error(at, $"'\\{c}' isn't an escape YAML knows. Write '\\\\' for a backslash.");
            }
        }

        private void AppendCodePoint(StringBuilder value, int at, int digits)
        {
            if (_pos + digits > _s.Length
                || !int.TryParse(_s.AsSpan(_pos, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
                || code < 0 || code > 0x10FFFF)
            {
                throw Error(at, $"This escape needs {digits} hexadecimal digits.");
            }

            _pos += digits;
            if (code is >= 0xD800 and <= 0xDFFF)
            {
                // A lone surrogate, as JavaScript would hold it.
                value.Append((char)code);
            }
            else
            {
                value.Append(char.ConvertFromUtf32(code));
            }
        }

        /// <summary>
        /// A <c>|</c> or <c>&gt;</c> block scalar, with its chomping (<c>-</c>, <c>+</c>) and optional
        /// indentation indicator, whose content is the lines below indented more than <paramref name="parentIndent"/>.
        /// </summary>
        private YamlScalar ParseBlockScalar(int parentIndent)
        {
            var start = _pos;
            var literal = Peek() == '|';
            _pos++;
            var chomp = ' ';
            var explicitIndent = 0;
            for (var i = 0; i < 2; i++)
            {
                var c = Peek();
                if ((c == '-' || c == '+') && chomp == ' ')
                {
                    chomp = c;
                    _pos++;
                }
                else if (c is >= '1' and <= '9' && explicitIndent == 0)
                {
                    explicitIndent = c - '0';
                    _pos++;
                }
            }

            var headerEnd = _pos;
            SkipInlineSpace();
            if (Peek() == '#' && _pos == headerEnd)
            {
                throw Error(_pos, "Put a space between the block indicator and a comment.");
            }

            SkipComment();
            if (!AtLineEnd(_pos))
            {
                throw Error(_pos, $"A {(literal ? "|" : ">")} block's text starts on the next line. Move it there, indented.");
            }

            var baseIndent = Math.Max(parentIndent, 0);
            var contentIndent = explicitIndent > 0 ? (parentIndent < 0 ? explicitIndent - 1 : baseIndent + explicitIndent) : -1;

            // Collect the lines: (start, end) of each, until one with content is indented too little.
            var lines = new List<(int Start, int End)>();
            var end = _pos;
            var scan = _pos;
            var maxLeadingBlankIndent = 0;
            while (true)
            {
                var length = BreakLength(scan);
                if (length == 0)
                {
                    break;
                }

                var lineStart = scan + length;
                if (lineStart >= _s.Length)
                {
                    // The file's last line break ends the last line; no empty line follows it.
                    break;
                }

                var lineEnd = lineStart;
                while (!AtLineEnd(lineEnd))
                {
                    lineEnd++;
                }

                var spaces = 0;
                while (lineStart + spaces < lineEnd && _s[lineStart + spaces] == ' ')
                {
                    spaces++;
                }

                var blank = lineStart + spaces == lineEnd;
                if (blank)
                {
                    if (contentIndent < 0)
                    {
                        maxLeadingBlankIndent = Math.Max(maxLeadingBlankIndent, spaces);
                    }

                    lines.Add((lineStart, lineEnd));
                    scan = lineEnd;
                    continue;
                }

                if (contentIndent < 0)
                {
                    if (spaces <= parentIndent || (parentIndent < 0 && spaces < 0))
                    {
                        break;
                    }

                    contentIndent = spaces;
                    if (maxLeadingBlankIndent > contentIndent)
                    {
                        throw Error(lineStart, "A blank line at the start of this block is indented more than its first line of text.");
                    }
                }

                if (spaces < contentIndent)
                {
                    if (_s[lineStart + spaces] == '\t' && spaces >= Math.Max(parentIndent + 1, 0))
                    {
                        throw Error(lineStart + spaces, "A tab indents this line of the block. Indent it with spaces.");
                    }

                    break;
                }

                lines.Add((lineStart, lineEnd));
                end = lineEnd;
                scan = lineEnd;
            }

            // Trailing blank lines belong to the block only through chomping.
            var contentLines = lines.Count;
            while (contentLines > 0 && IsBlankLine(lines[contentLines - 1]))
            {
                contentLines--;
            }

            var trailingBlank = lines.Count - contentLines;
            if (contentLines > 0)
            {
                end = lines[contentLines - 1].End;
            }

            if (contentIndent < 0)
            {
                contentIndent = Math.Max(parentIndent + 1, maxLeadingBlankIndent);
            }

            var text = new StringBuilder();
            if (literal)
            {
                for (var i = 0; i < contentLines; i++)
                {
                    if (i > 0)
                    {
                        text.Append('\n');
                    }

                    AppendLineText(text, lines[i], contentIndent);
                }
            }
            else
            {
                var previousMore = true;
                var first = true;
                var empties = 0;
                for (var i = 0; i < contentLines; i++)
                {
                    if (IsBlankLine(lines[i]) && LineLength(lines[i]) <= contentIndent)
                    {
                        empties++;
                        continue;
                    }

                    var lineStart = lines[i].Start + contentIndent;
                    var more = lineStart < lines[i].End && _s[lineStart] is ' ' or '\t';
                    if (first)
                    {
                        text.Append('\n', empties);
                    }
                    else if (!more && !previousMore)
                    {
                        if (empties == 0)
                        {
                            text.Append(' ');
                        }
                        else
                        {
                            text.Append('\n', empties);
                        }
                    }
                    else
                    {
                        text.Append('\n', empties + 1);
                    }

                    AppendLineText(text, lines[i], contentIndent);
                    previousMore = more;
                    first = false;
                    empties = 0;
                }
            }

            if (contentLines > 0)
            {
                switch (chomp)
                {
                    case '+':
                        text.Append('\n', 1 + trailingBlank);
                        break;
                    case ' ':
                        text.Append('\n');
                        break;
                }
            }
            else if (chomp == '+')
            {
                text.Append('\n', trailingBlank);
            }

            _pos = chomp == '+' && trailingBlank > 0 ? lines[^1].End : end;
            return new YamlScalar(Mark(start), _pos, text.ToString(), literal ? YamlScalarStyle.Literal : YamlScalarStyle.Folded);
        }

        private bool IsBlankLine((int Start, int End) line)
        {
            for (var i = line.Start; i < line.End; i++)
            {
                if (_s[i] != ' ')
                {
                    return false;
                }
            }

            return true;
        }

        private static int LineLength((int Start, int End) line) => line.End - line.Start;

        private void AppendLineText(StringBuilder text, (int Start, int End) line, int contentIndent)
        {
            var from = Math.Min(line.Start + contentIndent, line.End);
            text.Append(_s, from, line.End - from);
        }

        /// <summary>A <c>[ … ]</c> or <c>{ … }</c> collection, which may span lines.</summary>
        private YamlNode ParseFlow(int parentIndent)
        {
            Enter(_pos);
            try
            {
                var start = _pos;
                var isMapping = Peek() == '{';
                var close = isMapping ? '}' : ']';
                _pos++;
                YamlNode node = isMapping ? new YamlMapping(Mark(start), start, isFlow: true) : new YamlSequence(Mark(start), start, isFlow: true);
                while (true)
                {
                    SkipFlowSpace(start);
                    if (Peek() == close)
                    {
                        _pos++;
                        break;
                    }

                    if (node is YamlMapping mapping)
                    {
                        var key = ParseFlowItem(parentIndent);
                        if (key is not YamlScalar keyScalar)
                        {
                            throw Error(key.Start.Offset, "A mapping's key has to be text, not a list or mapping.");
                        }

                        if (mapping.Find(keyScalar.Value) is not null)
                        {
                            throw Error(keyScalar.Start.Offset, $"The key '{keyScalar.Value}' appears twice here. YAML allows each key once in a mapping; remove one.");
                        }

                        SkipFlowSpace(start);
                        YamlNode value;
                        if (Peek() == ':')
                        {
                            _pos++;
                            SkipFlowSpace(start);
                            value = Peek() is ',' || Peek() == close
                                ? new YamlScalar(Mark(_pos), _pos, "", YamlScalarStyle.Plain)
                                : ParseFlowItem(parentIndent);
                        }
                        else
                        {
                            value = new YamlScalar(Mark(_pos), _pos, "", YamlScalarStyle.Plain);
                        }

                        mapping.Add(new YamlEntry(keyScalar, value));
                    }
                    else
                    {
                        var item = ParseFlowItem(parentIndent);
                        SkipFlowSpace(start);
                        if (Peek() == ':')
                        {
                            throw Error(_pos, "'key: value' pairs inside [ ] aren't supported. Wrap the pair in { }.");
                        }

                        ((YamlSequence)node).Add(item);
                    }

                    SkipFlowSpace(start);
                    if (Peek() == ',')
                    {
                        _pos++;
                        continue;
                    }

                    if (Peek() == close)
                    {
                        _pos++;
                        break;
                    }

                    throw AtEnd
                        ? Error(start, $"This '{(isMapping ? '{' : '[')}' is never closed. Add the closing '{close}'.")
                        : Error(_pos, $"Expected ',' or '{close}' here.");
                }

                node.EndOffset = _pos;
                return node;
            }
            finally
            {
                _depth--;
            }
        }

        private void SkipFlowSpace(int flowStart)
        {
            while (true)
            {
                if (AtEnd)
                {
                    throw Error(flowStart, $"This '{_s[flowStart]}' is never closed. Add the closing '{(_s[flowStart] == '{' ? '}' : ']')}'.");
                }

                var c = Peek();
                if (c is ' ' or '\t')
                {
                    _pos++;
                }
                else if (IsBreakAt(_pos))
                {
                    _pos += BreakLength(_pos);
                }
                else if (c == '#' && (_pos == 0 || IsBlankAt(_pos - 1)))
                {
                    SkipComment();
                }
                else
                {
                    return;
                }
            }
        }

        private YamlNode ParseFlowItem(int parentIndent)
        {
            var c = Peek();
            switch (c)
            {
                case '[' or '{':
                    return ParseFlow(parentIndent);
                case '"' or '\'':
                    return ParseQuoted();
                case '&' or '*' or '!':
                    throw Unsupported(_pos);
                case ',' or ']' or '}':
                    throw Error(_pos, $"Unexpected '{c}'.");
                case '?' when IsBlankAt(_pos + 1):
                    throw Error(_pos, "Complex keys (? key) aren't supported in collection files.");
            }

            // A plain scalar inside a flow collection ends at , [ ] { } or ': ', and may fold over lines.
            var start = _pos;
            var value = new StringBuilder();
            var end = _pos;
            var pendingBreaks = 0;
            while (!AtEnd)
            {
                c = Peek();
                if (c is ',' or '[' or ']' or '{' or '}')
                {
                    break;
                }

                if (c == ':' && (IsBlankAt(_pos + 1) || Peek(1) is ',' or '[' or ']' or '{' or '}'))
                {
                    break;
                }

                if (c == '#' && _pos > start && IsBlankAt(_pos - 1))
                {
                    break;
                }

                if (IsBreakAt(_pos))
                {
                    _pos += BreakLength(_pos);
                    pendingBreaks++;
                    continue;
                }

                if (c is ' ' or '\t')
                {
                    _pos++;
                    continue;
                }

                if (end < _pos && value.Length > 0)
                {
                    if (pendingBreaks == 0)
                    {
                        value.Append(_s, end, _pos - end);
                    }
                    else if (pendingBreaks == 1)
                    {
                        value.Append(' ');
                    }
                    else
                    {
                        value.Append('\n', pendingBreaks - 1);
                    }
                }

                pendingBreaks = 0;
                value.Append(c);
                _pos++;
                end = _pos;
            }

            _pos = end;
            return new YamlScalar(Mark(start), end, value.ToString(), YamlScalarStyle.Plain);
        }
    }
}
