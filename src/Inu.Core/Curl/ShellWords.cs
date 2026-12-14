using System.Globalization;
using System.Text;

namespace Inu.Core.Curl;

/// <summary>The shell a pasted command was written for, whose quoting decides what its arguments are.</summary>
public enum ShellDialect
{
    /// <summary>bash and zsh, and every POSIX shell: <c>'…'</c>, <c>"…"</c>, <c>$'…'</c>, and <c>\</c> at a line's end.</summary>
    Posix,

    /// <summary>PowerShell 7.3 or later: <c>'…'</c>, <c>"…"</c>, and a backtick at a line's end.</summary>
    PowerShell,

    /// <summary>Windows' Command Prompt, then the C runtime's argument rules: <c>"…"</c>, <c>^</c> escapes, and <c>^</c> at a line's end.</summary>
    Cmd,
}

/// <summary>
/// A pasted command split into the arguments its shell would hand the program, or why it can't be.
/// </summary>
/// <param name="Words">The program, then its arguments, exactly as the program would receive them.</param>
/// <param name="Notes">
/// What the shell would have done that INU doesn't, one sentence each: a variable left as written,
/// or a pipe and what follows it left out.
/// </param>
public sealed record ShellCommand(IReadOnlyList<string> Words, IReadOnlyList<string> Notes, string? Error);

/// <summary>
/// Splits a pasted command line as its shell would (decision 138), without running anything:
/// quotes, escapes, and line continuations are read, and nothing is expanded. A variable is kept
/// as written and said; a command substitution, which would run a program, is refused; the command
/// ends where the shell's would, at an unquoted pipe, <c>;</c>, <c>&amp;</c>, redirection, or newline,
/// and what follows is said, not run.
/// </summary>
public static class ShellWords
{
    /// <summary>
    /// The shell whose line continuations the text uses: a backtick is PowerShell's, a caret (or
    /// Chrome's <c>^"</c>) Command Prompt's, and anything else, a backslash included, is read as POSIX.
    /// </summary>
    public static ShellDialect Detect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // One pass, allocating nothing: a pasted command can be megabytes of body.
        var caret = text.Contains("^\"", StringComparison.Ordinal);
        var backtick = false;
        var start = 0;
        while (start <= text.Length)
        {
            var newline = text.IndexOf('\n', start);
            var end = newline < 0 ? text.Length : newline;
            var line = text.AsSpan(start, end - start).TrimEnd(" \t\r");
            backtick |= line.EndsWith("`", StringComparison.Ordinal);
            caret |= line.EndsWith("^", StringComparison.Ordinal);
            if (newline < 0)
            {
                break;
            }

            start = newline + 1;
        }

        return backtick ? ShellDialect.PowerShell : caret ? ShellDialect.Cmd : ShellDialect.Posix;
    }

    /// <summary>The words of the first command in <paramref name="text"/>, read as <paramref name="dialect"/> reads them.</summary>
    public static ShellCommand Split(string text, ShellDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        // A clipboard on Windows holds CRLF; the command was written with LF, and a CR before a
        // continuation's newline would otherwise stop it being one.
        var reader = new Reader(Normalize(text));
        switch (dialect)
        {
            case ShellDialect.PowerShell:
                reader.ReadPowerShell();
                break;
            case ShellDialect.Cmd:
                reader.ReadCmd();
                break;
            default:
                reader.ReadPosix();
                break;
        }

        return reader.Result();
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class Reader(string text)
    {
        private readonly List<string> _words = [];
        private readonly StringBuilder _word = new();
        private readonly List<string> _variables = [];
        private bool _inWord;
        private int _at;
        private string? _error;
        private string? _rest;

        public ShellCommand Result()
        {
            if (_error is not null)
            {
                return new ShellCommand([], [], _error);
            }

            var notes = new List<string>();
            if (_variables.Count > 0)
            {
                var names = string.Join(", ", _variables.Distinct(StringComparer.Ordinal));
                notes.Add(_variables.Count == 1 && _variables[0] == "~"
                    ? "~ stands for your home directory in a shell, but INU doesn't run one, so it is sent as written. Put the full path in its place."
                    : $"{names} {(_variables.Distinct(StringComparer.Ordinal).Count() == 1 ? "is" : "are")} filled in by a shell, but INU doesn't run one, so {(_variables.Distinct(StringComparer.Ordinal).Count() == 1 ? "it is" : "they are")} sent as written. Put the value in its place in the tab.");
            }

            if (_rest is { } rest)
            {
                var shown = rest.Length > 60 ? rest[..59] + "…" : rest;
                notes.Add($"Only the first command is opened; '{shown}' after it isn't run.");
            }

            return new ShellCommand(_words, notes, null);
        }

        private bool AtEnd => _at >= text.Length;

        private char Current => text[_at];

        private char? Peek(int ahead = 1) => _at + ahead < text.Length ? text[_at + ahead] : null;

        private void Append(char c)
        {
            _word.Append(c);
            _inWord = true;
        }

        private void Append(string s)
        {
            _word.Append(s);
            _inWord = true;
        }

        private void EndWord()
        {
            if (_inWord)
            {
                _words.Add(_word.ToString());
            }

            _word.Clear();
            _inWord = false;
        }

        /// <summary>The command ends at <see cref="_at"/>; whatever else is there (from <paramref name="from"/>) is said, not run.</summary>
        private void Stop(int from)
        {
            EndWord();
            var rest = text[from..].Trim();
            if (rest.Length > 0)
            {
                _rest = rest.ReplaceLineEndings(" ");
            }

            _at = text.Length;
        }

        /// <summary>A newline: before the first word, a blank line to skip; after it, the end of the command.</summary>
        private void Newline()
        {
            EndWord();
            if (_words.Count == 0)
            {
                _at++;
                return;
            }

            Stop(_at + 1);
        }

        private void Refuse(string error)
        {
            // The first problem found is the one to fix first.
            _error ??= error;
            _at = text.Length;
        }

        private void SkipComment()
        {
            while (!AtEnd && Current != '\n')
            {
                _at++;
            }
        }

        // ---- POSIX (bash's rules, which zsh shares for everything a curl command uses) ----

        public void ReadPosix()
        {
            while (!AtEnd)
            {
                var c = Current;
                switch (c)
                {
                    case ' ' or '\t':
                        EndWord();
                        _at++;
                        break;
                    case '\n':
                        Newline();
                        break;
                    case '\\':
                        if (Peek() == '\n')
                        {
                            _at += 2;
                        }
                        else
                        {
                            if (Peek() is { } escaped)
                            {
                                Append(escaped);
                            }

                            _at += 2;
                        }

                        break;
                    case '\'':
                        ReadSingleQuoted(doubledQuoteEscapes: false);
                        break;
                    case '"':
                        _at++;
                        ReadPosixDoubleQuoted();
                        break;
                    case '$' when Peek() == '\'':
                        _at += 2;
                        ReadAnsiC();
                        break;
                    case '$' when Peek() == '"':
                        // $"…" is a translated string; with no translation it is "…".
                        _at += 2;
                        ReadPosixDoubleQuoted();
                        break;
                    case '$':
                        ReadPosixDollar();
                        break;
                    case '`':
                        RefuseSubstitution("`…`");
                        break;
                    case '#' when !_inWord:
                        SkipComment();
                        break;
                    case '~' when !_inWord && (Peek() is null or '/' or ' ' or '\t' or '\n'):
                        _variables.Add("~");
                        Append(c);
                        _at++;
                        break;
                    case '|' or '&' or ';' or '<' or '>' or '(' or ')':
                        StopAtOperator();
                        break;
                    default:
                        Append(c);
                        _at++;
                        break;
                }
            }

            EndWord();
        }

        /// <summary>
        /// An operator ends the command. A redirection's file descriptor (<c>2&gt;</c>) belongs to the
        /// redirection, not to the word before it.
        /// </summary>
        private void StopAtOperator()
        {
            var from = _at;
            if (Current is '<' or '>' && _inWord && _word.Length > 0 && _word.ToString().All(char.IsAsciiDigit) && text[_at - 1] != ' ')
            {
                from -= _word.Length;
                _word.Clear();
                _inWord = false;
            }

            Stop(from);
        }

        private void ReadSingleQuoted(bool doubledQuoteEscapes)
        {
            var start = _at;
            _inWord = true;
            _at++;
            while (true)
            {
                if (AtEnd)
                {
                    RefuseUnclosed('\'', start);
                    return;
                }

                if (Current == '\'')
                {
                    if (doubledQuoteEscapes && Peek() == '\'')
                    {
                        _word.Append('\'');
                        _at += 2;
                        continue;
                    }

                    _at++;
                    return;
                }

                _word.Append(Current);
                _at++;
            }
        }

        private void ReadPosixDoubleQuoted()
        {
            var start = _at - 1;
            _inWord = true;
            while (true)
            {
                if (AtEnd)
                {
                    RefuseUnclosed('"', start);
                    return;
                }

                var c = Current;
                if (c == '"')
                {
                    _at++;
                    return;
                }

                if (c == '\\' && Peek() is { } next && next is '$' or '`' or '"' or '\\' or '\n')
                {
                    if (next != '\n')
                    {
                        _word.Append(next);
                    }

                    _at += 2;
                    continue;
                }

                if (c == '$')
                {
                    ReadPosixDollar();
                    continue;
                }

                if (c == '`')
                {
                    RefuseSubstitution("`…`");
                    return;
                }

                _word.Append(c);
                _at++;
            }
        }

        /// <summary>A <c>$</c>: a variable kept as written and said, or a command substitution refused.</summary>
        private void ReadPosixDollar()
        {
            var next = Peek();
            if (next == '(')
            {
                RefuseSubstitution("$(…)");
                return;
            }

            var start = _at;
            if (next == '{')
            {
                var close = text.IndexOf('}', _at);
                var end = close < 0 ? text.Length : close + 1;
                KeepVariable(text[start..end]);
                _at = end;
                return;
            }

            if (next is { } first && (char.IsAsciiLetter(first) || first == '_'))
            {
                var end = _at + 1;
                while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_'))
                {
                    end++;
                }

                KeepVariable(text[start..end]);
                _at = end;
                return;
            }

            if (next is { } special && (char.IsAsciiDigit(special) || "@*#?$!-".Contains(special, StringComparison.Ordinal)))
            {
                KeepVariable(text.Substring(start, 2));
                _at += 2;
                return;
            }

            Append('$');
            _at++;
        }

        private void KeepVariable(string written)
        {
            _variables.Add(written);
            Append(written);
        }

        /// <summary>bash's <c>$'…'</c>: C's escapes, as bash's <c>ansic_quote</c> reads them.</summary>
        private void ReadAnsiC()
        {
            var start = _at - 2;
            _inWord = true;
            while (true)
            {
                if (AtEnd)
                {
                    RefuseUnclosed('\'', start, "$'");
                    return;
                }

                var c = Current;
                if (c == '\'')
                {
                    _at++;
                    return;
                }

                if (c != '\\' || Peek() is not { } e)
                {
                    _word.Append(c);
                    _at++;
                    continue;
                }

                _at += 2;
                switch (e)
                {
                    case 'a': _word.Append('\a'); break;
                    case 'b': _word.Append('\b'); break;
                    case 'e' or 'E': _word.Append('\e'); break;
                    case 'f': _word.Append('\f'); break;
                    case 'n': _word.Append('\n'); break;
                    case 'r': _word.Append('\r'); break;
                    case 't': _word.Append('\t'); break;
                    case 'v': _word.Append('\v'); break;
                    case '\\' or '\'' or '"' or '?': _word.Append(e); break;
                    case >= '0' and <= '7':
                        _at--;
                        AppendCode(ReadDigits(8, 3), asByte: true);
                        break;
                    case 'x':
                        AppendCode(ReadDigits(16, 2), asByte: true, fallback: "\\x");
                        break;
                    case 'u':
                        AppendCode(ReadDigits(16, 4), asByte: false, fallback: "\\u");
                        break;
                    case 'U':
                        AppendCode(ReadDigits(16, 8), asByte: false, fallback: "\\U");
                        break;
                    case 'c' when !AtEnd:
                        // Control-x: the character's low five bits.
                        _word.Append((char)(char.ToUpperInvariant(Current) & 0x1F));
                        _at++;
                        break;
                    default:
                        // An unknown escape is kept, backslash and all.
                        _word.Append('\\').Append(e);
                        break;
                }
            }
        }

        private int? ReadDigits(int radix, int max)
        {
            var value = 0;
            var count = 0;
            while (count < max && !AtEnd && Uri.IsHexDigit(Current) && (radix == 16 || Current is >= '0' and <= '7'))
            {
                value = (value * radix) + int.Parse(Current.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                _at++;
                count++;
            }

            return count == 0 ? null : value;
        }

        /// <summary>
        /// An octal or <c>\x</c> escape is one byte, which curl sends as that byte; INU's arguments
        /// are text, so a byte over 0x7F is read as the Latin-1 character with that number.
        /// <c>\u</c> and <c>\U</c> are a Unicode character, sent as UTF-8 as bash's would be.
        /// </summary>
        private void AppendCode(int? code, bool asByte, string? fallback = null)
        {
            if (code is not { } value)
            {
                _word.Append(fallback);
                return;
            }

            if (asByte)
            {
                _word.Append((char)(value & 0xFF));
            }
            else if (value <= 0x10FFFF && (value < 0xD800 || value > 0xDFFF))
            {
                _word.Append(char.ConvertFromUtf32(value));
            }
        }

        // ---- PowerShell 7.3 and later, which passes each argument to a native program as it reads it ----

        public void ReadPowerShell()
        {
            while (!AtEnd)
            {
                var c = Current;
                switch (c)
                {
                    case ' ' or '\t':
                        EndWord();
                        _at++;
                        break;
                    case '\n':
                        Newline();
                        break;
                    case '`':
                        if (Peek() == '\n')
                        {
                            _at += 2;
                        }
                        else
                        {
                            _at++;
                            AppendPowerShellEscape();
                        }

                        break;
                    case '\'':
                        ReadSingleQuoted(doubledQuoteEscapes: true);
                        break;
                    case '"':
                        ReadPowerShellDoubleQuoted();
                        break;
                    case '$':
                        ReadPowerShellDollar();
                        break;
                    case '#' when !_inWord:
                        SkipComment();
                        break;
                    case '(' when !_inWord:
                        RefuseSubstitution("(…)");
                        break;
                    case '|' or ';' or '>' or '<':
                        StopAtOperator();
                        break;
                    case '&' when Peek() == '&':
                        StopAtOperator();
                        break;
                    case '&' when !_inWord && _words.Count == 0:
                        // The call operator: & curl.exe … runs curl.exe.
                        _at++;
                        break;
                    case '&':
                        StopAtOperator();
                        break;
                    default:
                        Append(c);
                        _at++;
                        break;
                }
            }

            EndWord();
        }

        /// <summary>What follows a backtick, which <see cref="_at"/> is on: one of PowerShell's escapes, or the character itself.</summary>
        private void AppendPowerShellEscape()
        {
            if (AtEnd)
            {
                return;
            }

            var e = Current;
            _at++;
            Append(e switch
            {
                '0' => '\0',
                'a' => '\a',
                'b' => '\b',
                'e' => '\e',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'v' => '\v',
                _ => e,
            });
        }

        private void ReadPowerShellDoubleQuoted()
        {
            var start = _at;
            _inWord = true;
            _at++;
            while (true)
            {
                if (AtEnd)
                {
                    RefuseUnclosed('"', start);
                    return;
                }

                var c = Current;
                if (c == '"')
                {
                    if (Peek() == '"')
                    {
                        _word.Append('"');
                        _at += 2;
                        continue;
                    }

                    _at++;
                    return;
                }

                if (c == '`')
                {
                    _at++;
                    AppendPowerShellEscape();
                    continue;
                }

                if (c == '$')
                {
                    ReadPowerShellDollar();
                    if (_error is not null)
                    {
                        return;
                    }

                    continue;
                }

                _word.Append(c);
                _at++;
            }
        }

        private void ReadPowerShellDollar()
        {
            var next = Peek();
            if (next == '(')
            {
                RefuseSubstitution("$(…)");
                return;
            }

            var start = _at;
            if (next == '{')
            {
                var close = text.IndexOf('}', _at);
                var end = close < 0 ? text.Length : close + 1;
                KeepVariable(text[start..end]);
                _at = end;
                return;
            }

            if (next is { } first && (char.IsAsciiLetterOrDigit(first) || first is '_' or '?' or '^' or '$'))
            {
                var end = _at + 1;
                while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or ':'))
                {
                    end++;
                }

                if (end == _at + 1)
                {
                    end++;
                }

                KeepVariable(text[start..end]);
                _at = end;
                return;
            }

            Append('$');
            _at++;
        }

        // ---- Command Prompt: cmd.exe's carets and operators, then the C runtime's quotes and backslashes ----

        public void ReadCmd()
        {
            // cmd.exe hands the program its command line with carets taken out; the program's C
            // runtime then splits it into arguments. Both are needed: Chrome's "Copy as cURL (cmd)"
            // escapes every quote as ^" so that cmd.exe leaves it for the runtime.
            var line = new StringBuilder();
            var quoted = false;
            var end = text.Length;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\n')
                {
                    if (line.ToString().Trim().Length == 0)
                    {
                        line.Clear();
                        continue;
                    }

                    end = i;
                    break;
                }

                if (c == '%')
                {
                    // cmd.exe fills in %NAME% inside quotes too.
                    var close = text.IndexOf('%', i + 1);
                    var name = close > i + 1 ? text[(i + 1)..close] : "";
                    if (name.Length > 0 && name.All(n => char.IsAsciiLetterOrDigit(n) || n is '_' or '-'))
                    {
                        _variables.Add($"%{name}%");
                    }

                    line.Append(c);
                    continue;
                }

                if (quoted)
                {
                    if (c == '"')
                    {
                        quoted = false;
                    }

                    line.Append(c);
                    continue;
                }

                switch (c)
                {
                    case '"':
                        quoted = true;
                        line.Append(c);
                        break;
                    case '^' when i + 1 < text.Length:
                        i++;
                        if (text[i] == '\n')
                        {
                            // A caret ending a line joins the next, whose first character is
                            // escaped in turn: so ^ then an empty line is a newline in the argument.
                            if (i + 1 < text.Length)
                            {
                                i++;
                                line.Append(text[i]);
                            }
                        }
                        else
                        {
                            line.Append(text[i]);
                        }

                        break;
                    case '^':
                        break;
                    case '&' or '|' or '<' or '>':
                        end = i;
                        i = text.Length;
                        break;
                    default:
                        line.Append(c);
                        break;
                }
            }

            if (end < text.Length)
            {
                var rest = text[end..].TrimStart('\n').Trim();
                if (rest.Length > 0)
                {
                    _rest = rest.ReplaceLineEndings(" ");
                }
            }

            SplitLikeTheCRuntime(line.ToString());
        }

        /// <summary>
        /// The Microsoft C runtime's rules (since 2008): spaces and tabs separate arguments outside
        /// quotes; 2n backslashes before a quote are n and the quote opens or closes, 2n+1 are n and
        /// a quote; <c>""</c> inside quotes is a quote; backslashes elsewhere are themselves.
        /// </summary>
        private void SplitLikeTheCRuntime(string line)
        {
            var quoted = false;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (c == '\\')
                {
                    var count = 0;
                    while (i < line.Length && line[i] == '\\')
                    {
                        count++;
                        i++;
                    }

                    if (i < line.Length && line[i] == '"')
                    {
                        Append(new string('\\', count / 2));
                        if (count % 2 == 1)
                        {
                            Append('"');
                            continue;
                        }

                    }
                    else
                    {
                        Append(new string('\\', count));
                        i--;
                        continue;
                    }
                }

                c = line[i];
                if (c == '"')
                {
                    _inWord = true;
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        _word.Append('"');
                        i++;
                        continue;
                    }

                    quoted = !quoted;
                    continue;
                }

                if (!quoted && c is ' ' or '\t')
                {
                    EndWord();
                    continue;
                }

                Append(c);
            }

            EndWord();
        }

        private void RefuseSubstitution(string form) =>
            Refuse($"The command uses {form}, which runs another command to fill it in, and INU doesn't run a shell. Put the value it gives in its place, then paste the command again.");

        private void RefuseUnclosed(char quote, int start, string opening = "")
        {
            var line = text.AsSpan(0, start).Count('\n') + 1;
            Refuse($"The {(opening.Length > 0 ? opening : quote.ToString())}…{quote} quote that starts on line {line.ToString(CultureInfo.InvariantCulture)} is never closed. Check the whole command was copied.");
        }
    }
}
