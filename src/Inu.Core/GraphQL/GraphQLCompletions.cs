namespace Inu.Core.GraphQL;

public enum GraphQLCompletionKind
{
    Keyword,
    Field,
    Argument,
    InputField,
    EnumValue,
    Fragment,
    Type,
    Directive,
    Variable,
    Value,
}

/// <param name="Detail">Its type, as GraphQL writes it (<c>[User!]!</c>), or what it is (<c>fragment on User</c>).</param>
public sealed record GraphQLCompletionItem(string Label, GraphQLCompletionKind Kind, string? Detail = null, string? Description = null, bool IsDeprecated = false, string? DeprecationReason = null);

/// <summary>What can be typed at a place in a query, and the characters a choice replaces: the word already begun there.</summary>
public sealed record GraphQLCompletion(int ReplaceStart, int ReplaceEnd, IReadOnlyList<GraphQLCompletionItem> Items)
{
    public static GraphQLCompletion None(int offset) => new(offset, offset, []);
}

/// <summary>
/// Suggestions at the caret, as GraphiQL's (and Bruno's) editor makes them (PLAN §4.8, decision 137):
/// root and nested fields, arguments, input fields, enum values, fragment spreads, type conditions,
/// directives, and the operation's variables. The query is read up to the caret a token at a time,
/// never parsed whole, so a half-typed query, the usual case while typing, still gets suggestions.
/// </summary>
public static class GraphQLCompletions
{
    private static readonly string[] Locations = ["FIELD", "FRAGMENT_SPREAD", "INLINE_FRAGMENT"];

    public static GraphQLCompletion At(string text, int offset, GraphQLSchema? schema)
    {
        ArgumentNullException.ThrowIfNull(text);
        offset = Math.Clamp(offset, 0, text.Length);
        var tokens = GraphQLLexer.Tokenize(text);

        // Nothing is suggested inside a string or a comment.
        foreach (var token in tokens)
        {
            if (token.Start >= offset)
            {
                break;
            }

            var inside = token.Kind switch
            {
                GraphQLTokenKind.StringValue or GraphQLTokenKind.BlockStringValue or GraphQLTokenKind.Placeholder => offset < token.End,
                GraphQLTokenKind.Comment => offset <= token.End,
                GraphQLTokenKind.Invalid => text[token.Start] == '"' && offset <= token.End,
                _ => false,
            };
            if (inside)
            {
                return GraphQLCompletion.None(offset);
            }
        }

        var word = tokens.FindIndex(t => t.Kind == GraphQLTokenKind.Name && t.Start < offset && offset <= t.End);
        var replaceStart = word >= 0 ? tokens[word].Start : offset;
        var prefix = text[replaceStart..offset];
        var before = tokens.Where(t => t.End <= replaceStart && t.Kind is not (GraphQLTokenKind.Comment or GraphQLTokenKind.Invalid or GraphQLTokenKind.End)).ToList();

        var walk = new Walk(text, schema);
        foreach (var token in before)
        {
            walk.Take(token);
        }

        var items = walk.Suggest(Fragments(text, tokens));
        return new GraphQLCompletion(replaceStart, offset, Filter(items, prefix));
    }

    /// <summary>
    /// What the name under the caret is, as a place in the docs pane (M32): a field, an argument, an
    /// input field, an enum value, a type, or a directive. The query is read up to that name with the
    /// same walk completion uses, never parsed whole, so it works in a half-typed query as completion
    /// does: that is when a field's documentation is wanted. The caret counts as on a name from its
    /// first character to just after its last.
    /// </summary>
    internal static GraphQLDocsLocation? Locate(string text, int offset, GraphQLSchema schema)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(schema);
        offset = Math.Clamp(offset, 0, text.Length);
        var tokens = GraphQLLexer.Tokenize(text).Where(t => t.Kind is not (GraphQLTokenKind.Comment or GraphQLTokenKind.Invalid or GraphQLTokenKind.End)).ToList();
        var at = tokens.FindIndex(t => t.Kind == GraphQLTokenKind.Name && t.Start <= offset && offset <= t.End);
        if (at < 0)
        {
            // On a directive's '@' or a variable's '$': the name after it.
            at = tokens.FindIndex(t => t.Kind is GraphQLTokenKind.At or GraphQLTokenKind.Dollar && t.Start == offset);
            at = at >= 0 && at + 1 < tokens.Count && tokens[at + 1].Kind == GraphQLTokenKind.Name && tokens[at + 1].Start == tokens[at].End ? at + 1 : -1;
        }

        if (at < 0)
        {
            return null;
        }

        var walk = new Walk(text, schema);
        for (var i = 0; i < at; i++)
        {
            walk.Take(tokens[i]);
        }

        return walk.Locate(text[tokens[at].Start..tokens[at].End], tokens.Skip(at + 1).Take(2).ToList(), Fragments(text, GraphQLLexer.Tokenize(text)));
    }

    /// <summary>The ones that start with what's typed, then the ones that contain it; deprecated ones last; otherwise in the schema's order.</summary>
    private static List<GraphQLCompletionItem> Filter(IEnumerable<GraphQLCompletionItem> items, string prefix)
    {
        var all = items.ToList();
        var starting = all.Where(i => i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var containing = prefix.Length == 0 ? [] : all.Where(i => !i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase));
        return starting.Concat(containing).OrderBy(i => i.IsDeprecated).ToList();
    }

    /// <summary>Every <c>fragment Name on Type</c> in the document, before the caret or after it.</summary>
    private static List<(string Name, string Type)> Fragments(string text, List<GraphQLToken> tokens)
    {
        var fragments = new List<(string, string)>();
        var names = tokens.Where(t => t.Kind != GraphQLTokenKind.Comment).ToList();
        for (var i = 0; i + 3 < names.Count; i++)
        {
            if (names[i].Kind == GraphQLTokenKind.Name && Text(text, names[i]) == "fragment"
                && names[i + 1].Kind == GraphQLTokenKind.Name && names[i + 2].Kind == GraphQLTokenKind.Name && Text(text, names[i + 2]) == "on"
                && names[i + 3].Kind == GraphQLTokenKind.Name)
            {
                fragments.Add((Text(text, names[i + 1]), Text(text, names[i + 3])));
            }
        }

        return fragments;
    }

    private static string Text(string text, GraphQLToken token) => text[token.Start..token.End];

    private enum FrameKind
    {
        Document,
        OperationHead,
        VariableDefinitions,
        FragmentHead,
        SelectionSet,
        Arguments,
        ObjectValue,
        ListValue,
    }

    private sealed class Frame(FrameKind kind)
    {
        public FrameKind Kind { get; } = kind;

        /// <summary>A selection set's type, or an object value's input type.</summary>
        public GraphQLNamedType? Type { get; init; }

        /// <summary>An argument list's arguments; <c>null</c> when the field or directive isn't known.</summary>
        public IReadOnlyList<GraphQLInputValue>? Inputs { get; init; }

        /// <summary>What a list's items are.</summary>
        public GraphQLTypeRef? ItemType { get; init; }

        /// <summary>An argument list's field or directive, as a place in the docs pane (M32).</summary>
        public GraphQLDocsLocation? Owner { get; init; }

        public HashSet<string> Given { get; } = new(StringComparer.Ordinal);

        /// <summary>Arguments and object values: the input named, awaiting its value.</summary>
        public GraphQLInputValue? Input { get; set; }

        public bool ExpectsValue { get; set; }

        /// <summary>Selection sets: the field most recently named, whose arguments or selections may follow.</summary>
        public GraphQLFieldDefinition? Field { get; set; }

        /// <summary>Selection sets: 1 after <c>...</c>, 2 after <c>... on</c>, 3 once its type is named.</summary>
        public int Spread { get; set; }

        public GraphQLNamedType? SpreadType { get; set; }

        /// <summary>Fragment heads: 1 once named, 2 after <c>on</c>, 3 once its type is named.</summary>
        public int Step { get; set; }

        public GraphQLOperationType Operation { get; init; }
    }

    private sealed class Walk
    {
        private readonly string _text;
        private readonly GraphQLSchema? _schema;
        private readonly Stack<Frame> _frames = new();
        private readonly List<(string Name, string Type)> _variables = [];
        private GraphQLToken _previous = new(GraphQLTokenKind.End, 0, 0);
        private bool _afterAt;
        private GraphQLDirectiveDefinition? _directive;
        private bool _directiveLast;
        private string? _fragment;

        /// <summary>Where the variable being defined has its type written: -1 outside one, -2 just after its ':'.</summary>
        private int _typeStart = -1;
        private int _typeEnd;

        public Walk(string text, GraphQLSchema? schema)
        {
            _text = text;
            _schema = schema;
            _frames.Push(new Frame(FrameKind.Document));
        }

        private Frame Top => _frames.Peek();

        private void Pop()
        {
            if (_frames.Count > 1)
            {
                _frames.Pop();
            }
        }

        public void Take(GraphQLToken token)
        {
            var frame = Top;
            var word = token.Kind == GraphQLTokenKind.Name ? Text(_text, token) : null;
            var previous = _previous;
            _previous = token;

            // A directive's name, in any frame: its arguments may follow.
            if (_afterAt && word is not null)
            {
                _afterAt = false;
                _directive = _schema?.Directive(word);
                _directiveLast = true;
                return;
            }

            _afterAt = token.Kind == GraphQLTokenKind.At;
            var directiveArguments = _directiveLast && token.Kind == GraphQLTokenKind.ParenLeft;
            _directiveLast = false;
            if (directiveArguments)
            {
                _frames.Push(new Frame(FrameKind.Arguments) { Inputs = _directive?.Arguments, Owner = _directive is { } d ? GraphQLDocsLocation.Directive(d.Name) : null });
                return;
            }

            switch (frame.Kind)
            {
                case FrameKind.Document:
                    if (word is "query" or "mutation" or "subscription")
                    {
                        _variables.Clear();
                        _fragment = null;
                        var operation = word == "mutation" ? GraphQLOperationType.Mutation : word == "subscription" ? GraphQLOperationType.Subscription : GraphQLOperationType.Query;
                        _frames.Push(new Frame(FrameKind.OperationHead) { Operation = operation });
                    }
                    else if (word == "fragment")
                    {
                        _variables.Clear();
                        _fragment = null;
                        _frames.Push(new Frame(FrameKind.FragmentHead));
                    }
                    else if (token.Kind == GraphQLTokenKind.BraceLeft)
                    {
                        _variables.Clear();
                        _fragment = null;
                        _frames.Push(new Frame(FrameKind.SelectionSet) { Type = _schema?.RootType(GraphQLOperationType.Query) });
                    }

                    break;
                case FrameKind.OperationHead:
                    if (token.Kind == GraphQLTokenKind.ParenLeft)
                    {
                        _frames.Push(new Frame(FrameKind.VariableDefinitions));
                    }
                    else if (token.Kind == GraphQLTokenKind.BraceLeft)
                    {
                        _frames.Pop();
                        _frames.Push(new Frame(FrameKind.SelectionSet) { Type = _schema?.RootType(frame.Operation) });
                    }

                    break;
                case FrameKind.VariableDefinitions:
                    if (token.Kind is GraphQLTokenKind.ParenRight or GraphQLTokenKind.Equals or GraphQLTokenKind.At or GraphQLTokenKind.Dollar && _typeStart >= 0)
                    {
                        // The variable's type is written from after its ':' to here.
                        _variables[^1] = (_variables[^1].Name, _text[_typeStart.._typeEnd]);
                        _typeStart = -1;
                    }

                    if (token.Kind == GraphQLTokenKind.ParenRight)
                    {
                        Pop();
                    }
                    else if (word is not null && previous.Kind == GraphQLTokenKind.Dollar)
                    {
                        _variables.Add((word, ""));
                    }
                    else if (token.Kind == GraphQLTokenKind.Colon && _variables.Count > 0 && _variables[^1].Type.Length == 0)
                    {
                        _typeStart = -2;
                    }
                    else if (_typeStart != -1 && token.Kind is GraphQLTokenKind.Name or GraphQLTokenKind.BracketLeft or GraphQLTokenKind.BracketRight or GraphQLTokenKind.Bang)
                    {
                        _typeStart = _typeStart == -2 ? token.Start : _typeStart;
                        _typeEnd = token.End;
                    }

                    break;
                case FrameKind.FragmentHead:
                    if (word is not null)
                    {
                        if (frame.Step == 0)
                        {
                            _fragment = word;
                            frame.Step = 1;
                        }
                        else if (frame.Step == 1 && word == "on")
                        {
                            frame.Step = 2;
                        }
                        else if (frame.Step == 2)
                        {
                            frame.Step = 3;
                            frame.SpreadType = _schema?.Type(word);
                        }
                    }
                    else if (token.Kind == GraphQLTokenKind.BraceLeft)
                    {
                        _frames.Pop();
                        _frames.Push(new Frame(FrameKind.SelectionSet) { Type = frame.SpreadType });
                    }

                    break;
                case FrameKind.SelectionSet:
                    SelectionSet(frame, token, word);
                    break;
                case FrameKind.Arguments:
                case FrameKind.ObjectValue:
                    Inputs(frame, token, word);
                    break;
                case FrameKind.ListValue:
                    Value(frame, token, frame.ItemType);
                    break;
            }
        }

        private void SelectionSet(Frame frame, GraphQLToken token, string? word)
        {
            switch (token.Kind)
            {
                case GraphQLTokenKind.BraceRight:
                    Pop();
                    return;
                case GraphQLTokenKind.Spread:
                    frame.Spread = 1;
                    frame.Field = null;
                    return;
                case GraphQLTokenKind.ParenLeft:
                    var owner = frame.Type is { } parentType && frame.Field is { } named && parentType.Field(named.Name) is not null
                        ? GraphQLDocsLocation.Field(parentType.Name, named.Name)
                        : null;
                    _frames.Push(new Frame(FrameKind.Arguments) { Inputs = frame.Field?.Arguments, Owner = owner });
                    return;
                case GraphQLTokenKind.BraceLeft:
                    var type = frame.Spread switch
                    {
                        1 => frame.Type,
                        3 => frame.SpreadType,
                        _ => frame.Field is { } field ? _schema?.Type(field.Type.NamedType) : null,
                    };
                    frame.Spread = 0;
                    frame.Field = null;
                    _frames.Push(new Frame(FrameKind.SelectionSet) { Type = type });
                    return;
                case GraphQLTokenKind.Name:
                    if (frame.Spread == 1)
                    {
                        frame.Spread = word == "on" ? 2 : 0;
                    }
                    else if (frame.Spread == 2)
                    {
                        frame.Spread = 3;
                        frame.SpreadType = _schema?.Type(word!);
                    }
                    else
                    {
                        // A field, or an alias that ':' turns the next name into the field of.
                        frame.Spread = 0;
                        frame.Field = frame.Type is { } parent && _schema is not null ? _schema.Field(parent, word!) : null;
                    }

                    return;
                default:
                    return;
            }
        }

        /// <summary>An argument list or an input object's fields: a name, ':', a value, and again.</summary>
        private void Inputs(Frame frame, GraphQLToken token, string? word)
        {
            var closes = frame.Kind == FrameKind.Arguments ? GraphQLTokenKind.ParenRight : GraphQLTokenKind.BraceRight;
            if (token.Kind == closes)
            {
                Pop();
                return;
            }

            if (frame.ExpectsValue)
            {
                frame.ExpectsValue = Value(frame, token, frame.Input?.Type);
                return;
            }

            if (word is not null)
            {
                frame.Given.Add(word);
                frame.Input = frame.Kind == FrameKind.Arguments ? frame.Inputs?.FirstOrDefault(i => i.Name == word) : frame.Type?.InputField(word);
            }
            else if (token.Kind == GraphQLTokenKind.Colon)
            {
                frame.ExpectsValue = true;
            }
        }

        /// <summary>A token where a value of <paramref name="type"/> goes; whether a value is still expected after it.</summary>
        private bool Value(Frame frame, GraphQLToken token, GraphQLTypeRef? type)
        {
            switch (token.Kind)
            {
                case GraphQLTokenKind.Dollar:
                    return true;
                case GraphQLTokenKind.BracketLeft:
                    var item = type?.Nullable is { Kind: GraphQLTypeRefKind.List } list ? list.OfType : type?.Nullable;
                    _frames.Push(new Frame(FrameKind.ListValue) { ItemType = item });
                    return false;
                case GraphQLTokenKind.BraceLeft:
                    _frames.Push(new Frame(FrameKind.ObjectValue) { Type = type is null ? null : _schema?.Type(type.NamedType) });
                    return false;
                case GraphQLTokenKind.BracketRight when frame.Kind == FrameKind.ListValue:
                    Pop();
                    return false;
                default:
                    return frame.Kind == FrameKind.ListValue;
            }
        }

        /// <summary>
        /// The place <paramref name="word"/> documents, read where the walk has got to: the tokens
        /// before it have been taken, and <paramref name="next"/> are the two after it, which tell an
        /// alias (<c>alias: field</c>) from a field.
        /// </summary>
        public GraphQLDocsLocation? Locate(string word, List<GraphQLToken> next, List<(string Name, string Type)> fragments)
        {
            var schema = _schema!;
            var frame = Top;
            if (_previous.Kind == GraphQLTokenKind.At)
            {
                return schema.Directive(word) is { } directive ? GraphQLDocsLocation.Directive(directive.Name) : null;
            }

            if (_previous.Kind == GraphQLTokenKind.Dollar)
            {
                // A variable: the type it's defined with, once that's written.
                var defined = _variables.LastOrDefault(v => v.Name == word).Type;
                return frame.Kind != FrameKind.VariableDefinitions && !string.IsNullOrEmpty(defined) ? TypeNamed(defined.Trim('[', ']', '!', ' ')) : null;
            }

            switch (frame.Kind)
            {
                case FrameKind.Document:
                    return word switch
                    {
                        "query" => Root(GraphQLOperationType.Query),
                        "mutation" => Root(GraphQLOperationType.Mutation),
                        "subscription" => Root(GraphQLOperationType.Subscription),
                        _ => null,
                    };
                case FrameKind.VariableDefinitions:
                    return _typeStart != -1 ? TypeNamed(word) : null;
                case FrameKind.FragmentHead:
                    return frame.Step == 2 ? TypeNamed(word) : null;
                case FrameKind.SelectionSet:
                    if (frame.Spread == 1)
                    {
                        return word == "on" ? null : fragments.Where(f => f.Name == word).Select(f => TypeNamed(f.Type)).FirstOrDefault();
                    }

                    if (frame.Spread == 2)
                    {
                        return TypeNamed(word);
                    }

                    if (frame.Type is not { } parent)
                    {
                        return null;
                    }

                    // An alias names nothing in the schema: the field after its ':' is what it asks for.
                    var name = next is [{ Kind: GraphQLTokenKind.Colon }, { Kind: GraphQLTokenKind.Name } field, ..] ? _text[field.Start..field.End] : word;
                    if (parent.Field(name) is not null)
                    {
                        return GraphQLDocsLocation.Field(parent.Name, name);
                    }

                    // __typename, __schema, and __type: the type each answers with.
                    return schema.Field(parent, name) is { } meta ? TypeNamed(meta.Type.NamedType) : null;
                case FrameKind.Arguments:
                    if (frame.ExpectsValue)
                    {
                        return EnumValue(frame.Input?.Type, word);
                    }

                    return frame.Owner is { } owner && frame.Inputs?.Any(i => i.Name == word) == true ? owner with { Item = word } : null;
                case FrameKind.ObjectValue:
                    if (frame.ExpectsValue)
                    {
                        return EnumValue(frame.Input?.Type, word);
                    }

                    return frame.Type?.InputField(word) is not null ? GraphQLDocsLocation.Type(frame.Type.Name, word) : null;
                case FrameKind.ListValue:
                    return EnumValue(frame.ItemType, word);
                default:
                    return null;
            }
        }

        private GraphQLDocsLocation? Root(GraphQLOperationType operation) =>
            _schema!.RootType(operation) is { } root ? GraphQLDocsLocation.Type(root.Name) : null;

        private GraphQLDocsLocation? TypeNamed(string name) =>
            _schema!.Type(name) is { } type ? GraphQLDocsLocation.Type(type.Name) : null;

        private GraphQLDocsLocation? EnumValue(GraphQLTypeRef? type, string word) =>
            type is not null && _schema!.Type(type.NamedType) is { Kind: GraphQLTypeKind.Enum } named && named.EnumValues.Any(v => v.Name == word)
                ? GraphQLDocsLocation.Type(named.Name, word)
                : null;

        public IEnumerable<GraphQLCompletionItem> Suggest(List<(string Name, string Type)> fragments)
        {
            var frame = Top;
            if (_previous.Kind == GraphQLTokenKind.At)
            {
                return Directives(frame);
            }

            if (_previous.Kind == GraphQLTokenKind.Dollar)
            {
                return frame.Kind == FrameKind.VariableDefinitions ? [] : _variables.Select(v => new GraphQLCompletionItem(v.Name, GraphQLCompletionKind.Variable, v.Type.Length == 0 ? null : v.Type));
            }

            switch (frame.Kind)
            {
                case FrameKind.Document:
                    return Keywords();
                case FrameKind.VariableDefinitions:
                    return _previous.Kind is GraphQLTokenKind.Colon or GraphQLTokenKind.BracketLeft ? Types(t => t.IsInput) : [];
                case FrameKind.FragmentHead:
                    return frame.Step switch
                    {
                        1 => [new GraphQLCompletionItem("on", GraphQLCompletionKind.Keyword)],
                        2 => Types(t => t.IsComposite),
                        _ => [],
                    };
                case FrameKind.SelectionSet:
                    return Selections(frame, fragments);
                case FrameKind.Arguments:
                    return frame.ExpectsValue
                        ? Values(frame.Input?.Type)
                        : (frame.Inputs ?? []).Where(a => !frame.Given.Contains(a.Name)).Select(a => new GraphQLCompletionItem(a.Name, GraphQLCompletionKind.Argument, a.Type.ToString(), a.Description));
                case FrameKind.ObjectValue:
                    return frame.ExpectsValue
                        ? Values(frame.Input?.Type)
                        : (frame.Type?.InputFields ?? []).Where(a => !frame.Given.Contains(a.Name)).Select(a => new GraphQLCompletionItem(a.Name, GraphQLCompletionKind.InputField, a.Type.ToString(), a.Description));
                case FrameKind.ListValue:
                    return Values(frame.ItemType);
                default:
                    return [];
            }
        }

        private IEnumerable<GraphQLCompletionItem> Keywords()
        {
            yield return new GraphQLCompletionItem("query", GraphQLCompletionKind.Keyword);
            if (_schema is null || _schema.MutationType is not null)
            {
                yield return new GraphQLCompletionItem("mutation", GraphQLCompletionKind.Keyword);
            }

            if (_schema is null || _schema.SubscriptionType is not null)
            {
                yield return new GraphQLCompletionItem("subscription", GraphQLCompletionKind.Keyword);
            }

            yield return new GraphQLCompletionItem("fragment", GraphQLCompletionKind.Keyword);
        }

        private IEnumerable<GraphQLCompletionItem> Selections(Frame frame, List<(string Name, string Type)> fragments)
        {
            var parent = frame.Type;
            if (frame.Spread == 1)
            {
                // A fragment that can apply here, but not the one being written: it can't spread itself.
                var usable = fragments.Where(f => f.Name != _fragment && Applies(parent, f.Type)).Select(f => new GraphQLCompletionItem(f.Name, GraphQLCompletionKind.Fragment, $"fragment on {f.Type}"));
                return usable.Append(new GraphQLCompletionItem("on", GraphQLCompletionKind.Keyword));
            }

            if (frame.Spread == 2)
            {
                return Types(t => t.IsComposite && Applies(parent, t.Name));
            }

            if (parent is null || _schema is null)
            {
                return [];
            }

            return GraphQLSchema.FieldsOf(parent).Select(f => new GraphQLCompletionItem(f.Name, GraphQLCompletionKind.Field, f.Type.ToString(), f.Description, f.IsDeprecated, f.DeprecationReason));
        }

        /// <summary>Whether a fragment on <paramref name="condition"/> can apply in a selection on <paramref name="parent"/>; anything can when either isn't known.</summary>
        private bool Applies(GraphQLNamedType? parent, string condition) =>
            parent is null || _schema?.Type(condition) is not { IsComposite: true } type || GraphQLSchema.Overlap(parent, type);

        private IEnumerable<GraphQLCompletionItem> Types(Func<GraphQLNamedType, bool> which) =>
            _schema is null
                ? []
                : _schema.Types.Where(t => which(t) && !t.Name.StartsWith("__", StringComparison.Ordinal)).Select(t => new GraphQLCompletionItem(t.Name, GraphQLCompletionKind.Type, Kind(t.Kind), t.Description));

        private static string Kind(GraphQLTypeKind kind) => kind switch
        {
            GraphQLTypeKind.InputObject => "input",
            _ => kind.ToString().ToLowerInvariant(),
        };

        private IEnumerable<GraphQLCompletionItem> Directives(Frame frame)
        {
            if (_schema is null)
            {
                return [];
            }

            IReadOnlyList<string> locations = frame.Kind switch
            {
                FrameKind.OperationHead => [frame.Operation.ToString().ToUpperInvariant()],
                FrameKind.FragmentHead => ["FRAGMENT_DEFINITION"],
                FrameKind.VariableDefinitions => ["VARIABLE_DEFINITION"],
                FrameKind.SelectionSet => Locations,
                _ => [],
            };
            return _schema.Directives.Where(d => d.Locations.Any(locations.Contains)).Select(d => new GraphQLCompletionItem(d.Name, GraphQLCompletionKind.Directive, "@" + d.Name, d.Description));
        }

        private IEnumerable<GraphQLCompletionItem> Values(GraphQLTypeRef? type)
        {
            if (type is null || _schema is null)
            {
                return [];
            }

            var named = _schema.Type(type.NamedType);
            if (named?.Kind == GraphQLTypeKind.Enum)
            {
                return named.EnumValues.Select(v => new GraphQLCompletionItem(v.Name, GraphQLCompletionKind.EnumValue, named.Name, v.Description, v.IsDeprecated, v.DeprecationReason));
            }

            if (named?.Name == "Boolean")
            {
                return [new GraphQLCompletionItem("true", GraphQLCompletionKind.Value, "Boolean"), new GraphQLCompletionItem("false", GraphQLCompletionKind.Value, "Boolean")];
            }

            return [];
        }
    }
}
