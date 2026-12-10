using System.Text;

namespace Inu.Core.Collections.Bru;

/// <summary>
/// Reads a <c>.bru</c> environment file (<c>environments/&lt;name&gt;.bru</c>) as <c>@usebruno/lang</c>
/// 0.42.0's <c>envToJson</c> grammar reads it, after Bruno's CLI turns CR LF into LF (decision 123):
/// <c>vars { … }</c>, <c>vars:secret [ … ]</c>, <c>vars:externalsecrets:&lt;type&gt; { … }</c>,
/// <c>extends</c>, and <c>color:</c>, in any order and any number, lists joined. This is a third
/// grammar beside the request and folder ones <see cref="BruParser"/> reads: its multiline values are
/// indented four spaces, it has no quoted names, and its lists are comma-separated.
/// </summary>
internal sealed class BruEnvironmentReader
{
    private readonly string _s;
    private int _pos;

    private BruEnvironmentReader(string source) => _s = source;

    public static (CollectionEnvironment? Environment, CollectionFileError? Error) Read(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        var source = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var reader = new BruEnvironmentReader(source);
        try
        {
            return (reader.File(path), null);
        }
        catch (Failure failure)
        {
            var (line, column) = Position(source, failure.Offset);
            return (null, new CollectionFileError(path, line, column, failure.Message));
        }
    }

    private static (int Line, int Column) Position(string source, int offset)
    {
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < offset && i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return (line, offset - lineStart + 1);
    }

    private bool AtEnd => _pos >= _s.Length;

    private char Current => _s[_pos];

    private bool At(string text) => _s.AsSpan(_pos).StartsWith(text, StringComparison.Ordinal);

    /// <summary><c>BruEnvFile = (vars | secretvars | externalsecrets | extends | color)*</c>, merged as <c>_.mergeWith</c> with lists joined.</summary>
    private CollectionEnvironment File(string path)
    {
        var variables = new List<CollectionVariable>();
        string? extends = null;
        List<string>? extendsList = null;
        string? secretsType = null;
        var secretNames = new List<string>();
        while (true)
        {
            // A syntactic rule: Ohm's space (every character up to U+0020) may come between blocks.
            while (!AtEnd && Current <= ' ')
            {
                _pos++;
            }

            if (AtEnd)
            {
                break;
            }

            var start = _pos;
            if (At("vars") && TryDictionaryAfter(4, out var pairs))
            {
                // vars: each pair a variable, ~ turning it off, its type from its annotations.
                variables.AddRange(pairs.Select(p => Variable(p.Key, p.Value, p.Annotations, secret: false)).Where(v => v is not null)!);
            }
            else if (At("vars:secret"))
            {
                _pos += "vars:secret".Length;
                var items = Array(start);
                variables.AddRange(items.Select(i => Variable(i.Name, "", i.Annotations, secret: true)).Where(v => v is not null)!);
            }
            else if (At("vars:externalsecrets:"))
            {
                _pos += "vars:externalsecrets:".Length;
                var nameStart = _pos;
                while (!AtEnd && Current is not (' ' or '\t' or '\n' or '{'))
                {
                    _pos++;
                }

                if (_pos == nameStart)
                {
                    throw new Failure(_pos, "vars:externalsecrets: needs the secret provider's name before its '{'.");
                }

                var type = _s[nameStart.._pos];
                if (!TryDictionaryAfter(0, out var secretPairs))
                {
                    throw new Failure(_pos, $"vars:externalsecrets:{type} needs a '{{' block of name: reference lines.");
                }

                // envToJson keeps only providers it knows, and only named entries.
                if (KnownSecretProviders.Contains(type))
                {
                    secretsType = type;
                    secretNames.AddRange(secretPairs.Select(p => p.Key.StartsWith('~') ? p.Key[1..] : p.Key).Where(n => n.Length > 0));
                }
            }
            else if (At("extends"))
            {
                _pos += "extends".Length;
                if (TryExtendsList(out var names))
                {
                    // An empty list, or one with a name a file can't have, is no parent at all.
                    var valid = names.Select(CollectionEnvironments.ValidName).ToList();
                    if (valid.Count > 0 && valid.All(n => n is not null))
                    {
                        // _.mergeWith joins lists; a list replaces a single name.
                        extendsList = [.. extendsList ?? [], .. valid.Select(n => n!)];
                        extends = null;
                    }
                }
                else if (!AtEnd && Current == ':')
                {
                    _pos++;
                    var valueStart = _pos;
                    SkipToLineEnd();
                    if (CollectionEnvironments.ValidName(_s[valueStart.._pos]) is { } name)
                    {
                        extends = name;
                        extendsList = null;
                    }
                }
                else
                {
                    throw new Failure(_pos, "extends needs ': <environment>' or a [ … ] list of environments.");
                }
            }
            else if (At("color:"))
            {
                _pos += "color:".Length;
                SkipToLineEnd();
            }
            else
            {
                var end = _pos;
                while (end < _s.Length && _s[end] > ' ' && _s[end] != '{')
                {
                    end++;
                }

                var name = _s[_pos..end];
                throw new Failure(_pos, name.Length == 0
                    ? "Bruno expects a block here, such as vars { … } or vars:secret [ … ]."
                    : $"'{(name.Length > 40 ? name[..40] + "…" : name)}' isn't something Bruno reads in an environment file: it reads vars, vars:secret, vars:externalsecrets, extends, and color.");
            }
        }

        return new CollectionEnvironment(Path.GetFileNameWithoutExtension(path), path, variables)
        {
            Extends = extends,
            ExtendsList = extendsList,
            ExternalSecretsType = secretsType,
            ExternalSecretNames = secretNames,
        };
    }

    // SECRET_PROVIDER_IDENTIFIER_FIELDS's names in @usebruno/lang 0.42.0.
    private static readonly HashSet<string> KnownSecretProviders =
        ["aws-secrets-manager", "azure-key-vault", "gcp-secrets-manager", "hashicorp-vault-cloud", "hashicorp-vault-server", "one-password"];

    private static CollectionVariable? Variable(string key, string value, IReadOnlyList<string> annotations, bool secret)
    {
        var enabled = !key.StartsWith('~');
        var name = enabled ? key : key[1..];
        return name.Length == 0 && secret ? null : new CollectionVariable(name, value, enabled, BruReader.TypeOf(annotations), secret);
    }

    private void SkipToLineEnd()
    {
        while (!AtEnd && Current != '\n')
        {
            _pos++;
        }
    }

    private void SkipSt()
    {
        while (!AtEnd && Current is ' ' or '\t')
        {
            _pos++;
        }
    }

    private void SkipStNl()
    {
        while (!AtEnd && Current is ' ' or '\t' or '\n')
        {
            _pos++;
        }
    }

    private bool AtTagend() => At("\n}");

    /// <summary>
    /// After a keyword of <paramref name="skip"/> characters: <c>dictionary = st* "{" pairlist? tagend</c>,
    /// with <c>pairlist = optionalnl* pair (~tagend stnl* pair)* (~tagend space)*</c>. Leaves the
    /// position where it was when no <c>{</c> follows; a block opened and not closed is an error.
    /// </summary>
    private bool TryDictionaryAfter(int skip, out List<(string Key, string Value, IReadOnlyList<string> Annotations)> pairs)
    {
        pairs = [];
        var start = _pos;
        _pos += skip;
        SkipSt();
        if (AtEnd || Current != '{')
        {
            _pos = start;
            return false;
        }

        var brace = _pos;
        _pos++;
        var afterBrace = _pos;
        while (!AtTagend() && !AtEnd && Current == '\n')
        {
            _pos++;
        }

        if (TryPair(out var first))
        {
            pairs.Add(first);
            while (!AtTagend())
            {
                var save = _pos;
                SkipStNl();
                if (TryPair(out var pair))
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
            _pos = afterBrace;
        }

        if (!AtTagend())
        {
            throw AtEnd
                ? new Failure(brace, "This block isn't closed: Bruno expects a '}' on a line of its own after its last line.")
                : new Failure(_pos, "Bruno expects 'name: value' here, or the block's closing '}' on a line of its own.");
        }

        _pos += 2;
        return true;
    }

    /// <summary><c>pair = st* pairannotations st* key st* ":" st* value st*</c>; the position is unchanged when it fails.</summary>
    private bool TryPair(out (string Key, string Value, IReadOnlyList<string> Annotations) pair)
    {
        var start = _pos;
        SkipSt();
        var annotations = Annotations();
        SkipSt();
        var keyStart = _pos;
        while (!AtEnd && Current is not (' ' or '\t' or '\n' or ':'))
        {
            _pos++;
        }

        var key = Bru.JsText.Trim(_s[keyStart.._pos]);
        SkipSt();
        if (AtEnd || Current != ':')
        {
            _pos = start;
            pair = default;
            return false;
        }

        _pos++;
        SkipSt();
        string value;
        if (TryMultiline(out var multiline))
        {
            value = multiline;
        }
        else
        {
            // singlelinevalue = valuechar*; valuechar = ~(nl | tagend | multilinetextblockstart) any
            var valueStart = _pos;
            while (!AtEnd && Current != '\n' && !At("'''\n"))
            {
                _pos++;
            }

            value = Bru.JsText.Trim(_s[valueStart.._pos]);
        }

        SkipSt();
        pair = (key, value, annotations);
        return true;
    }

    /// <summary>
    /// <c>multilinetextblock = "'''" nl (~(nl st* "'''") any)* nl st* "'''"</c>: each line loses its
    /// first four characters (the env grammar's indent), and the whole is trimmed.
    /// </summary>
    private bool TryMultiline(out string value)
    {
        value = "";
        if (!At("'''\n"))
        {
            return false;
        }

        var contentStart = _pos + 4;
        for (var i = contentStart; i < _s.Length; i++)
        {
            if (_s[i] != '\n')
            {
                continue;
            }

            var j = i + 1;
            while (j < _s.Length && _s[j] is ' ' or '\t')
            {
                j++;
            }

            if (_s.AsSpan(j).StartsWith("'''", StringComparison.Ordinal))
            {
                var lines = _s[contentStart..i].Split('\n').Select(l => l.Length > 4 ? l[4..] : "");
                value = Bru.JsText.Trim(string.Join('\n', lines));
                _pos = j + 3;
                return true;
            }
        }

        return false;
    }

    /// <summary><c>pairannotations = annotationentry*</c>, each <c>st* "@" name args? ~":" st* nl</c>: the names, in order.</summary>
    private List<string> Annotations()
    {
        var names = new List<string>();
        while (true)
        {
            var save = _pos;
            SkipSt();
            if (AtEnd || Current != '@')
            {
                _pos = save;
                return names;
            }

            _pos++;
            var nameStart = _pos;
            while (!AtEnd && Current is not ('(' or ')' or ' ' or '\t' or '\r' or '\n' or ':'))
            {
                _pos++;
            }

            var name = _s[nameStart.._pos];
            var beforeArgs = _pos;
            if (!TryAnnotationArgs())
            {
                _pos = beforeArgs;
            }

            if (name.Length == 0 || (!AtEnd && Current == ':'))
            {
                _pos = save;
                return names;
            }

            SkipSt();
            if (AtEnd || Current != '\n')
            {
                _pos = save;
                return names;
            }

            _pos++;
            names.Add(name);
        }
    }

    /// <summary><c>"(" (multiline | 'single' | "double" | unquoted) ")"</c>, the first alternative that matches taken.</summary>
    private bool TryAnnotationArgs()
    {
        if (AtEnd || Current != '(')
        {
            return false;
        }

        _pos++;
        if (At("'''") && _s.IndexOf("'''", _pos + 3, StringComparison.Ordinal) is var close and >= 0)
        {
            _pos = close + 3;
        }
        else if (!AtEnd && Current == '\'' && _s.IndexOf('\'', _pos + 1) is var quote and >= 0)
        {
            _pos = quote + 1;
        }
        else if (!AtEnd && Current == '"' && ClosingQuote(_pos + 1) is var end and >= 0)
        {
            _pos = end + 1;
        }
        else
        {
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

    private int ClosingQuote(int from)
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
    /// <c>array = st* "[" stnl* valuelist stnl* "]"</c>, <c>valuelist = stnl* arrayvalue stnl* ("," stnl* arrayvalue)*</c>,
    /// <c>arrayvalue = pairannotations st* (~(nl | st | "[" | "]" | ",") any)*</c>: each item's name
    /// trimmed, with its annotations; items without a name left out.
    /// </summary>
    private List<(string Name, IReadOnlyList<string> Annotations)> Array(int blockStart)
    {
        SkipSt();
        if (AtEnd || Current != '[')
        {
            throw new Failure(_pos, "vars:secret needs a [ … ] list of names.");
        }

        _pos++;
        SkipStNl();
        var items = new List<(string, IReadOnlyList<string>)> { ArrayValue() };
        SkipStNl();
        while (!AtEnd && Current == ',')
        {
            _pos++;
            SkipStNl();
            items.Add(ArrayValue());
        }

        SkipStNl();
        if (AtEnd || Current != ']')
        {
            throw new Failure(AtEnd ? blockStart : _pos, AtEnd
                ? "This vars:secret list isn't closed: Bruno expects a ']' after its names."
                : "Bruno expects ',' between the names in vars:secret, or the list's closing ']'.");
        }

        _pos++;
        return [.. items.Where(i => i.Item1.Length > 0)];
    }

    private (string Name, IReadOnlyList<string> Annotations) ArrayValue()
    {
        var annotations = Annotations();
        SkipSt();
        var start = _pos;
        while (!AtEnd && Current is not ('\n' or ' ' or '\t' or '[' or ']' or ','))
        {
            _pos++;
        }

        return (Bru.JsText.Trim(_s[start.._pos]), annotations);
    }

    /// <summary>
    /// <c>extendslist = st* "[" stnl* extendsvaluelist stnl* "]"</c>: quoted names with backslash
    /// escapes, or bare ones up to a line break, bracket, or comma, trimmed; empty ones left out.
    /// </summary>
    private bool TryExtendsList(out List<string> names)
    {
        names = [];
        var start = _pos;
        SkipSt();
        if (AtEnd || Current != '[')
        {
            _pos = start;
            return false;
        }

        _pos++;
        SkipStNl();
        names.Add(ExtendsValue());
        SkipStNl();
        while (!AtEnd && Current == ',')
        {
            _pos++;
            SkipStNl();
            names.Add(ExtendsValue());
        }

        SkipStNl();
        if (AtEnd || Current != ']')
        {
            throw new Failure(_pos, "Bruno expects ',' between the environments extends names, or the list's closing ']'.");
        }

        _pos++;
        names.RemoveAll(n => n.Length == 0);
        return true;
    }

    private string ExtendsValue()
    {
        if (!AtEnd && Current == '"')
        {
            var value = new StringBuilder();
            var i = _pos + 1;
            while (i < _s.Length && _s[i] != '"' && _s[i] != '\n')
            {
                if (_s[i] == '\\' && i + 1 < _s.Length)
                {
                    // unescapeAnnotationDoubleQuotedArg: \r, \n, \t, \", and \\; any other stays as written.
                    value.Append(_s[i + 1] switch
                    {
                        'r' => "\r",
                        'n' => "\n",
                        't' => "\t",
                        '"' or '\\' => _s[i + 1].ToString(),
                        _ => _s.Substring(i, 2),
                    });
                    i += 2;
                    continue;
                }

                value.Append(_s[i]);
                i++;
            }

            if (i < _s.Length && _s[i] == '"')
            {
                _pos = i + 1;
                return value.ToString();
            }
        }

        var start = _pos;
        while (!AtEnd && Current is not ('\n' or '[' or ']' or ','))
        {
            _pos++;
        }

        return Bru.JsText.Trim(_s[start.._pos]);
    }

    private sealed class Failure(int offset, string message) : Exception(message)
    {
        public int Offset { get; } = offset;
    }
}
