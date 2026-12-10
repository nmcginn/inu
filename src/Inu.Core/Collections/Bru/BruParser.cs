namespace Inu.Core.Collections.Bru;

/// <summary>Which of Bruno's two <c>.bru</c> grammars a file is read with.</summary>
internal enum BruGrammar
{
    /// <summary>A request file: <c>bruToJson</c>.</summary>
    Request,

    /// <summary><c>collection.bru</c> and <c>folder.bru</c>: <c>collectionBruToJson</c>, fewer blocks and stricter braces.</summary>
    Folder,
}

/// <summary>How a block's content is written: <c>name: value</c> pairs, indented text, or an example.</summary>
internal enum BruBlockKind
{
    Dictionary,

    /// <summary><c>assert</c>: like a dictionary, but a name may have spaces in it.</summary>
    Assert,
    Text,
    Example,
}

/// <summary>A parsed <c>.bru</c> file: its blocks in file order, and its source exactly as read.</summary>
internal sealed record BruDocument(string Source, IReadOnlyList<BruBlock> Blocks);

/// <summary>
/// One block: <c>headers { … }</c>, <c>body:json { … }</c>. <see cref="Pairs"/> for a dictionary,
/// <see cref="Text"/> (taken out two spaces, as Bruno's <c>outdentString</c> does) for text.
/// <see cref="Offset"/> is its name's first character and <see cref="End"/> just after its closing
/// <c>}</c>, so a block can be replaced in the file's text (M23).
/// </summary>
internal sealed record BruBlock(string Name, BruBlockKind Kind, int Offset, int Line, int Column, IReadOnlyList<BruPair> Pairs, string Text)
{
    public int End { get; init; }
}

/// <summary>
/// One <c>name: value</c> line (or lines, for a <c>'''</c> value): the name as Bruno reads it
/// (quotes and escapes taken off, a <c>~</c> kept), and the value trimmed as Bruno trims it, or
/// its items when it's a <c>[ … ]</c> list. <see cref="Offset"/> is the name's first character
/// (its <c>~</c> or quote), <see cref="Start"/> the first of any <c>@annotation</c> lines above it,
/// <see cref="ValueOffset"/> the value's first, and <see cref="End"/> just after the value.
/// </summary>
internal sealed record BruPair(string Key, string Value, IReadOnlyList<string>? List, int Offset, int End, int Line, int Column, int ValueLine, int ValueColumn)
{
    public int Start { get; init; }

    public int ValueOffset { get; init; }

    /// <summary>The names of the <c>@annotation</c> lines above it, in order: <c>number</c> for <c>@number</c>.</summary>
    public IReadOnlyList<string> Annotations { get; init; } = [];

    /// <summary>The value as JavaScript's <c>String()</c> makes it: a list's items joined with commas.</summary>
    public string Text => List is null ? Value : string.Join(',', List);
}

/// <summary>Where and why a <c>.bru</c> file couldn't be read, 1-based.</summary>
internal sealed record BruParseError(int Line, int Column, string Message);

/// <summary>
/// A hand-written reader for Bruno's <c>.bru</c> files (decision 118), accepting exactly what the
/// Ohm grammars in <c>@usebruno/lang</c> 0.42.0 accept (the version <c>@usebruno/cli</c> 4.4.0
/// uses) and reading values as its semantics do. Each rule below mirrors one of the grammar's,
/// named in its comment; PEG's ordered choice and greedy repetition are kept, quirks included,
/// because what Bruno reads is what a collection means. What Bruno rejects is a located error.
/// </summary>
internal sealed class BruParser
{
    // Every block each grammar knows. A name not here fails the file in Bruno too.
    private static readonly Dictionary<string, BruBlockKind> RequestBlocks = Blocks(
        dictionaries:
        [
            "meta", "get", "post", "put", "delete", "patch", "options", "head", "connect", "trace", "http", "grpc", "ws",
            "query", "params:path", "params:query", "headers", "metadata",
            "auth:awsv4", "auth:basic", "auth:bearer", "auth:digest", "auth:ntlm", "auth:oauth1", "auth:oauth2", "auth:wsse", "auth:apikey", "auth:akamai-edgegrid",
            "auth:oauth2:additional_params:auth_req:headers", "auth:oauth2:additional_params:auth_req:queryparams",
            "auth:oauth2:additional_params:access_token_req:headers", "auth:oauth2:additional_params:access_token_req:queryparams",
            "auth:oauth2:additional_params:access_token_req:body", "auth:oauth2:additional_params:refresh_token_req:headers",
            "auth:oauth2:additional_params:refresh_token_req:queryparams", "auth:oauth2:additional_params:refresh_token_req:body",
            "body:form-urlencoded", "body:multipart-form", "body:file", "body:grpc", "body:ws",
            "vars:pre-request", "vars:post-response", "app", "settings",
        ],
        texts:
        [
            "body", "body:json", "body:text", "body:xml", "body:sparql", "body:graphql", "body:graphql:vars",
            "script:pre-request", "script:post-response", "script:grpc:before-call-start", "script:grpc:before-message-send",
            "script:grpc:after-message-receive", "script:grpc:after-call-end", "tests", "docs",
        ],
        assert: true,
        example: true);

    private static readonly Dictionary<string, BruBlockKind> FolderBlocks = Blocks(
        dictionaries:
        [
            "meta", "query", "headers", "auth",
            "auth:awsv4", "auth:basic", "auth:bearer", "auth:digest", "auth:ntlm", "auth:oauth1", "auth:oauth2", "auth:wsse", "auth:apikey", "auth:akamai-edgegrid",
            "auth:oauth2:additional_params:auth_req:headers", "auth:oauth2:additional_params:auth_req:queryparams",
            "auth:oauth2:additional_params:access_token_req:headers", "auth:oauth2:additional_params:access_token_req:queryparams",
            "auth:oauth2:additional_params:access_token_req:body", "auth:oauth2:additional_params:refresh_token_req:headers",
            "auth:oauth2:additional_params:refresh_token_req:queryparams", "auth:oauth2:additional_params:refresh_token_req:body",
            "vars:pre-request", "vars:post-response",
        ],
        texts: ["script:pre-request", "script:post-response", "tests", "docs"],
        assert: false,
        example: false);

    private readonly string _s;
    private readonly BruGrammar _grammar;
    private readonly int[] _lineStarts;
    private int _pos;

    private BruParser(string source, BruGrammar grammar)
    {
        _s = source;
        _grammar = grammar;
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        _lineStarts = [.. starts];
    }

    /// <summary>The file's blocks, or the first place Bruno would stop reading it.</summary>
    public static (BruDocument? Document, BruParseError? Error) Parse(string source, BruGrammar grammar)
    {
        ArgumentNullException.ThrowIfNull(source);
        var parser = new BruParser(source, grammar);
        try
        {
            return (parser.File(), null);
        }
        catch (Failure failure)
        {
            var (line, column) = parser.Position(failure.Offset);
            return (null, new BruParseError(line, column, failure.Message));
        }
    }

    private static Dictionary<string, BruBlockKind> Blocks(string[] dictionaries, string[] texts, bool assert, bool example)
    {
        var blocks = new Dictionary<string, BruBlockKind>(StringComparer.Ordinal);
        foreach (var name in dictionaries)
        {
            blocks[name] = BruBlockKind.Dictionary;
        }

        foreach (var name in texts)
        {
            blocks[name] = BruBlockKind.Text;
        }

        if (assert)
        {
            blocks["assert"] = BruBlockKind.Assert;
        }

        if (example)
        {
            blocks["example"] = BruBlockKind.Example;
        }

        return blocks;
    }

    /// <summary>The 1-based line and column of <paramref name="offset"/>, in UTF-16 characters.</summary>
    public (int Line, int Column) Position(int offset)
    {
        var index = Array.BinarySearch(_lineStarts, offset);
        var line = index >= 0 ? index : ~index - 1;
        return (line + 1, offset - _lineStarts[line] + 1);
    }

    private bool AtEnd => _pos >= _s.Length;

    private char Current => _s[_pos];

    /// <summary><c>BruFile = (block)*</c>, a syntactic rule, so Ohm's <c>space</c> (every character up to U+0020) may come between blocks and after the last.</summary>
    private BruDocument File()
    {
        var blocks = new List<BruBlock>();
        var known = _grammar == BruGrammar.Request ? RequestBlocks : FolderBlocks;
        while (true)
        {
            SkipSpace();
            if (AtEnd)
            {
                return new BruDocument(_s, blocks);
            }

            // A block's name is followed by spaces or tabs and '{' (`st* "{"`), so the name is
            // the run of characters up to the first of those, and must be one the grammar knows:
            // a shorter known name ("head" in "headers") would need a space or '{' where that run goes on.
            var start = _pos;
            while (!AtEnd && Current > ' ' && Current != '{')
            {
                _pos++;
            }

            var name = _s[start.._pos];
            if (!known.TryGetValue(name, out var kind))
            {
                var where = _grammar == BruGrammar.Request ? "a request file" : "a collection.bru or folder.bru";
                throw new Failure(start, name.Length == 0
                    ? "Bruno expects the name of a block here, such as meta or headers, before its '{'."
                    : $"'{Shorten(name)}' isn't a block Bruno reads in {where}, so Bruno can't open this file either.");
            }

            blocks.Add(kind switch
            {
                BruBlockKind.Text => TextBlock(name, start),
                BruBlockKind.Example => ExampleBlock(name, start),
                _ => Dictionary(name, start, kind),
            });
        }
    }

    /// <summary>
    /// <c>dictionary = st* "{" st* pairlist? tagend</c> (no <c>st*</c> after the brace in the folder
    /// grammar, nor in <c>assertdictionary</c>); <c>pairlist = optionalnl* pair (~tagend stnl* pair)* (~tagend space)*</c>.
    /// </summary>
    private BruBlock Dictionary(string name, int start, BruBlockKind kind)
    {
        OpenBrace(name);
        if (_grammar == BruGrammar.Request && kind == BruBlockKind.Dictionary)
        {
            SkipSt();
        }

        var pairs = new List<BruPair>();
        var afterBrace = _pos;
        while (!AtTagend() && TryNl())
        {
        }

        if (TryPair(kind, out var first))
        {
            pairs.Add(first);
            while (!AtTagend())
            {
                var save = _pos;
                while (!AtEnd && (Current is ' ' or '\t' || AtNl()))
                {
                    _pos += Current == '\r' ? 2 : 1;
                }

                if (TryPair(kind, out var pair))
                {
                    pairs.Add(pair);
                }
                else
                {
                    _pos = save;
                    break;
                }
            }

            while (!AtTagend() && !AtEnd && Current <= ' ')
            {
                _pos++;
            }
        }
        else
        {
            // `pairlist?` matched nothing, so the closing brace must come straight after the opening one.
            _pos = afterBrace;
            var lineEnd = afterBrace;
            while (lineEnd < _s.Length && _s[lineEnd] is ' ' or '\t')
            {
                lineEnd++;
            }

            if (lineEnd > afterBrace && lineEnd < _s.Length && _s[lineEnd] is '\r' or '\n')
            {
                // These grammars have no `st*` after the brace, so trailing spaces stop them reading the block.
                throw new Failure(afterBrace, $"Bruno can't read spaces after the '{{' of {(kind == BruBlockKind.Assert ? "an assert block" : "a block in a collection.bru or folder.bru")}. Take them out.");
            }
        }

        if (!TryTagend())
        {
            throw NotClosed(name, start);
        }

        var (line, column) = Position(start);
        return new BruBlock(name, kind, start, line, column, pairs, "") { End = _pos };
    }

    /// <summary>
    /// <c>pair = st* pairannotations st* (quoted_key | key) st* ":" st* value st*</c>, or
    /// <c>assertpair</c>, whose key may have spaces in it. Leaves the position where it was when it fails.
    /// </summary>
    private bool TryPair(BruBlockKind kind, out BruPair pair)
    {
        var start = _pos;
        SkipSt();
        var annotationsStart = _pos;
        List<string>? annotations = null;
        while (true)
        {
            var save = _pos;
            if (!TryAnnotationEntry(out var annotation))
            {
                _pos = save;
                break;
            }

            (annotations ??= []).Add(annotation);
        }

        SkipSt();
        var keyStart = _pos;
        string key;
        if (kind == BruBlockKind.Assert)
        {
            // assertkey = ~tagend assertkeychar*; assertkeychar = ~(tagend | nl | ":") any
            while (!AtEnd && !AtNl() && Current != ':')
            {
                _pos++;
            }

            key = JsText.Trim(_s[keyStart.._pos]);
        }
        else if (TryQuotedKey(out var quoted))
        {
            key = quoted;
        }
        else
        {
            // key = keychar*; keychar = ~(tagend | st | nl | ":") any
            while (!AtEnd && Current is not (' ' or '\t' or ':') && !AtNl())
            {
                _pos++;
            }

            key = JsText.Trim(_s[keyStart.._pos]);
        }

        SkipSt();
        if (AtEnd || Current != ':')
        {
            _pos = start;
            pair = null!;
            return false;
        }

        _pos++;
        SkipSt();
        var valueStart = _pos;
        IReadOnlyList<string>? list = null;
        string value;
        if (TryList(out var items))
        {
            list = items;
            value = "";
        }
        else if (TryMultiline(out var multiline))
        {
            value = JsText.Trim(multiline);
        }
        else
        {
            // singlelinevalue = valuechar*; valuechar = ~(nl | tagend) any
            while (!AtEnd && !AtNl())
            {
                _pos++;
            }

            value = JsText.Trim(_s[valueStart.._pos]);
        }

        var end = _pos;
        SkipSt();
        var (line, column) = Position(keyStart);
        var (valueLine, valueColumn) = Position(valueStart);
        pair = new BruPair(key, value, list, keyStart, end, line, column, valueLine, valueColumn) { Start = annotationsStart, ValueOffset = valueStart, Annotations = annotations ?? [] };
        return true;
    }

    /// <summary><c>quoted_key = "~"? "\"" (esc_quote_char | quoted_key_char)* "\""</c>: only <c>\"</c> is an escape.</summary>
    private bool TryQuotedKey(out string key)
    {
        var start = _pos;
        var builder = new System.Text.StringBuilder();
        if (!AtEnd && Current == '~')
        {
            builder.Append('~');
            _pos++;
        }

        if (AtEnd || Current != '"')
        {
            _pos = start;
            key = "";
            return false;
        }

        _pos++;
        while (!AtEnd)
        {
            if (Current == '\\' && _pos + 1 < _s.Length && _s[_pos + 1] == '"')
            {
                builder.Append('"');
                _pos += 2;
            }
            else if (Current == '"')
            {
                _pos++;
                key = builder.ToString();
                return true;
            }
            else if (AtNl())
            {
                break;
            }
            else
            {
                builder.Append(Current);
                _pos++;
            }
        }

        _pos = start;
        key = "";
        return false;
    }

    /// <summary>
    /// <c>list = st* "[" nl+ listitems? st* nl+ st* "]"</c>; <c>listitems = listitem (nl+ listitem)*</c>;
    /// <c>listitem = st+ (alnum | "_" | "-")+ st*</c>. Greedy as PEG is: an empty list's newlines are
    /// all taken by the first <c>nl+</c>, so Bruno doesn't read <c>[</c> on its own line followed by <c>]</c> as a list.
    /// </summary>
    private bool TryList(out List<string> items)
    {
        var start = _pos;
        items = [];
        SkipSt();
        if (AtEnd || Current != '[')
        {
            _pos = start;
            return false;
        }

        _pos++;
        if (!TryNl())
        {
            _pos = start;
            return false;
        }

        while (TryNl())
        {
        }

        if (TryListItem(out var item))
        {
            items.Add(item);
            while (true)
            {
                var save = _pos;
                if (!TryNl())
                {
                    break;
                }

                while (TryNl())
                {
                }

                if (!TryListItem(out item))
                {
                    _pos = save;
                    break;
                }

                items.Add(item);
            }
        }

        SkipSt();
        if (!TryNl())
        {
            _pos = start;
            return false;
        }

        while (TryNl())
        {
        }

        SkipSt();
        if (AtEnd || Current != ']')
        {
            _pos = start;
            return false;
        }

        _pos++;
        return true;
    }

    private bool TryListItem(out string item)
    {
        var start = _pos;
        item = "";
        if (AtEnd || Current is not (' ' or '\t'))
        {
            return false;
        }

        SkipSt();
        var textStart = _pos;
        // Ohm's alnum: a Unicode letter (Lu, Ll, Lt, Lm, Lo) or 0-9.
        while (!AtEnd && (char.IsLetter(Current) || char.IsAsciiDigit(Current) || Current is '_' or '-'))
        {
            _pos++;
        }

        if (_pos == textStart)
        {
            _pos = start;
            return false;
        }

        item = _s[textStart.._pos];
        SkipSt();
        return true;
    }

    /// <summary>
    /// <c>multilinetextblock = "'''" (~"'''" any)* "'''" st* contenttypeannotation?</c> (the folder
    /// grammar has no annotation): each line of what's between loses its first four characters, as
    /// Bruno's <c>line.slice(4)</c> does, and an annotation is put back after a space.
    /// </summary>
    private bool TryMultiline(out string value)
    {
        value = "";
        if (!_s.AsSpan(_pos).StartsWith("'''", StringComparison.Ordinal))
        {
            return false;
        }

        var contentStart = _pos + 3;
        var close = _s.IndexOf("'''", contentStart, StringComparison.Ordinal);
        if (close < 0)
        {
            return false;
        }

        var lines = _s[contentStart..close].Split('\n');
        value = string.Join('\n', lines.Select(l => l.Length > 4 ? l[4..] : ""));
        _pos = close + 3;
        if (_grammar == BruGrammar.Request)
        {
            // `st*` belongs to the multiline block, so it is taken whether or not an annotation follows.
            SkipSt();
            const string annotation = "@contentType(";
            if (_s.AsSpan(_pos).StartsWith(annotation, StringComparison.Ordinal) && _s.IndexOf(')', _pos + annotation.Length) is var end and >= 0)
            {
                value = $"{value} {_s[_pos..(end + 1)]}";
                _pos = end + 1;
            }
        }

        return true;
    }

    /// <summary>
    /// <c>annotationentry = st* annotation ~":" st* nl</c>, an <c>@name(arg)</c> line above a pair
    /// (Bruno keeps it as the pair's description, or a variable's type, decision 123).
    /// </summary>
    private bool TryAnnotationEntry(out string name)
    {
        name = "";
        SkipSt();
        if (AtEnd || Current != '@')
        {
            return false;
        }

        _pos++;
        // annotationname = annotationchar+; annotationchar = ~("(" | ")" | " " | "\t" | "\r" | "\n" | ":") any
        var nameStart = _pos;
        while (!AtEnd && Current is not ('(' or ')' or ' ' or '\t' or '\r' or '\n' or ':'))
        {
            _pos++;
        }

        if (_pos == nameStart)
        {
            return false;
        }

        name = _s[nameStart.._pos];

        // annotationargs?: "(" annotationargscontents ")", the first alternative that matches taken.
        var save = _pos;
        if (!TryAnnotationArgs())
        {
            _pos = save;
        }

        if (!AtEnd && Current == ':')
        {
            return false;
        }

        SkipSt();
        return TryNl();
    }

    private bool TryAnnotationArgs()
    {
        if (AtEnd || Current != '(')
        {
            return false;
        }

        _pos++;
        if (_s.AsSpan(_pos).StartsWith("'''", StringComparison.Ordinal) && _s.IndexOf("'''", _pos + 3, StringComparison.Ordinal) is var close and >= 0)
        {
            _pos = close + 3;
        }
        else if (!AtEnd && Current == '\'' && _s.IndexOf('\'', _pos + 1) is var quote and >= 0)
        {
            _pos = quote + 1;
        }
        else if (!AtEnd && Current == '"' && ClosingDoubleQuote(_pos + 1) is var end and >= 0)
        {
            _pos = end + 1;
        }
        else
        {
            // annotationunquotedarg = (~")" any)*
            while (!AtEnd && Current != ')')
            {
                _pos++;
            }
        }

        if (AtEnd || Current != ')')
        {
            return false;
        }

        _pos++;
        return true;
    }

    /// <summary>The closing quote of <c>"…"</c> with backslash escapes, or -1.</summary>
    private int ClosingDoubleQuote(int from)
    {
        for (var i = from; i < _s.Length; i++)
        {
            if (_s[i] == '\\')
            {
                i++;
            }
            else if (_s[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// <c>name st* "{" nl* textblock tagend</c>; <c>textblock = textline (~tagend nl textline)*</c>:
    /// every line up to the first that starts with <c>}</c>. The leading newlines are the grammar's,
    /// not the text's, as in Bruno.
    /// </summary>
    private BruBlock TextBlock(string name, int start)
    {
        OpenBrace(name);
        while (TryNl())
        {
        }

        var textStart = _pos;
        SkipLine();
        while (!AtTagend())
        {
            if (!TryNl())
            {
                break;
            }

            SkipLine();
        }

        var textEnd = _pos;
        if (!TryTagend())
        {
            throw NotClosed(name, start);
        }

        var (line, column) = Position(start);
        return new BruBlock(name, BruBlockKind.Text, start, line, column, [], Outdent(_s[textStart..textEnd])) { End = _pos };
    }

    /// <summary><c>example = "example" st* "{" nl* examplecontent tagend</c>; <c>examplecontent = (~tagend any)*</c>. INU reads none of it.</summary>
    private BruBlock ExampleBlock(string name, int start)
    {
        OpenBrace(name);
        while (TryNl())
        {
        }

        while (!AtEnd && !AtTagend())
        {
            _pos++;
        }

        if (!TryTagend())
        {
            throw NotClosed(name, start);
        }

        var (line, column) = Position(start);
        return new BruBlock(name, BruBlockKind.Example, start, line, column, [], "") { End = _pos };
    }

    private void OpenBrace(string name)
    {
        SkipSt();
        if (AtEnd || Current != '{')
        {
            throw new Failure(_pos, $"Bruno expects '{{' after '{Shorten(name)}', on the same line.");
        }

        _pos++;
    }

    /// <summary>
    /// The error for a block whose closing <c>}</c> wasn't found where Bruno looks for it: the line
    /// that stopped the block, or, at the end of the file, the block itself.
    /// </summary>
    private Failure NotClosed(string name, int start)
    {
        while (!AtEnd && Current <= ' ')
        {
            _pos++;
        }

        if (AtEnd)
        {
            return new Failure(start, $"The {name} block isn't closed: Bruno ends a block with '}}' at the start of a line.");
        }

        if (Current == '}' && _pos > 0 && _s[_pos - 1] == '\n')
        {
            return new Failure(_pos, $"The {name} block has only blank lines in it, which Bruno can't read. Take them out, or take out the block.");
        }

        if (Current == '}')
        {
            return new Failure(_pos, $"The {name} block's closing '}}' must be at the very start of its line, as Bruno writes it.");
        }

        return new Failure(_pos, name == "assert"
            ? "Each line of an assert block is 'expression: operator value'; this one isn't, or the block above it isn't closed."
            : $"Each line of the {name} block is 'name: value'; this one isn't, or the block isn't closed. A name with a space, a colon, a quote, or a brace in it is written in double quotes.");
    }

    /// <summary><c>(~"\r\n" ~"\n" any)*</c>: to the end of the line, a lone carriage return included.</summary>
    private void SkipLine()
    {
        while (!AtEnd && !AtNl())
        {
            _pos++;
        }
    }

    /// <summary><c>st*</c>: spaces and tabs.</summary>
    private void SkipSt()
    {
        while (!AtEnd && Current is ' ' or '\t')
        {
            _pos++;
        }
    }

    /// <summary>Ohm's <c>space</c>: any character up to U+0020, line breaks included.</summary>
    private void SkipSpace()
    {
        while (!AtEnd && Current <= ' ')
        {
            _pos++;
        }
    }

    /// <summary><c>nl = "\r"? "\n"</c></summary>
    private bool AtNl() => !AtEnd && (Current == '\n' || (Current == '\r' && _pos + 1 < _s.Length && _s[_pos + 1] == '\n'));

    private bool TryNl()
    {
        if (!AtNl())
        {
            return false;
        }

        _pos += Current == '\r' ? 2 : 1;
        return true;
    }

    /// <summary><c>tagend = nl "}"</c></summary>
    private bool AtTagend()
    {
        if (!AtNl())
        {
            return false;
        }

        var brace = _pos + (Current == '\r' ? 2 : 1);
        return brace < _s.Length && _s[brace] == '}';
    }

    private bool TryTagend()
    {
        if (!AtTagend())
        {
            return false;
        }

        _pos += Current == '\r' ? 3 : 2;
        return true;
    }

    /// <summary>Bruno's <c>outdentString</c>: split at any line break, two leading spaces off each line, joined with <c>\n</c>.</summary>
    internal static string Outdent(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        // Only CR, LF, and CRLF, as /\r\n|\r|\n/ splits; .NET's ReplaceLineEndings would split at a form feed and U+2028 too.
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        return string.Join('\n', lines.Select(l => l.StartsWith("  ", StringComparison.Ordinal) ? l[2..] : l));
    }

    private static string Shorten(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private sealed class Failure(int offset, string message) : Exception(message)
    {
        public int Offset { get; } = offset;
    }
}
