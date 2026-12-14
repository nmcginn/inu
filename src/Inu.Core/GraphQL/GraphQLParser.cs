namespace Inu.Core.GraphQL;

/// <summary>A document, or the first place it stops being GraphQL.</summary>
public sealed record GraphQLParseResult(GraphQLDocument? Document, GraphQLDiagnostic? Error);

/// <summary>
/// Reads a GraphQL executable document (spec §2, October 2021) with <see cref="GraphQLLexer"/>'s
/// tokens. Like graphql-js, which Bruno's editor uses, it stops at the first syntax error and says
/// where; validation (<see cref="GraphQLValidator"/>) only runs on a document that reads.
/// </summary>
public static class GraphQLParser
{
    private static readonly HashSet<string> TypeSystemKeywords =
        new(["schema", "scalar", "type", "interface", "union", "enum", "input", "directive", "extend"], StringComparer.Ordinal);

    public static GraphQLParseResult Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reader = new Reader(text);
        try
        {
            return new GraphQLParseResult(reader.Document(), null);
        }
        catch (SyntaxError error)
        {
            return new GraphQLParseResult(null, GraphQLText.Diagnostic(text, error.Start, error.Length, error.Message));
        }
    }

    /// <summary>How a token is named in a message: <c>'}'</c>, <c>name 'user'</c>, <c>the end of the query</c>.</summary>
    internal static string Describe(string text, GraphQLToken token) => token.Kind switch
    {
        GraphQLTokenKind.End => "the end of the query",
        GraphQLTokenKind.Name => $"name '{text[token.Start..token.End]}'",
        GraphQLTokenKind.IntValue or GraphQLTokenKind.FloatValue => $"number {text[token.Start..token.End]}",
        GraphQLTokenKind.StringValue or GraphQLTokenKind.BlockStringValue => "a string",
        GraphQLTokenKind.Placeholder => $"the variable {text[token.Start..token.End]}",
        _ => $"'{text[token.Start..token.End]}'",
    };

    /// <summary>Internal to the parser: caught in <see cref="Parse"/>, never thrown out of it.</summary>
    private sealed class SyntaxError(int start, int length, string message) : Exception(message)
    {
        public int Start { get; } = start;

        public int Length { get; } = length;
    }

    private sealed class Reader
    {
        private readonly string _text;
        private readonly List<GraphQLToken> _tokens;
        private int _index;

        public Reader(string text)
        {
            _text = text;
            _tokens = GraphQLLexer.Tokenize(text).Where(t => t.Kind != GraphQLTokenKind.Comment).ToList();
        }

        private GraphQLToken Peek => _tokens[_index];

        private GraphQLToken PeekAt(int ahead) => _tokens[Math.Min(_index + ahead, _tokens.Count - 1)];

        private int LastEnd => _index == 0 ? 0 : _tokens[_index - 1].End;

        private string TextOf(GraphQLToken token) => _text[token.Start..token.End];

        private bool Is(GraphQLTokenKind kind) => Peek.Kind == kind;

        private bool IsKeyword(string word) => Peek.Kind == GraphQLTokenKind.Name && TextOf(Peek) == word;

        private GraphQLToken Advance()
        {
            var token = Peek;
            if (token.Kind == GraphQLTokenKind.Invalid)
            {
                throw new SyntaxError(token.Start, token.Length, token.Error!);
            }

            if (token.Kind != GraphQLTokenKind.End)
            {
                _index++;
            }

            return token;
        }

        private SyntaxError Unexpected(string expected)
        {
            var token = Peek;
            if (token.Kind == GraphQLTokenKind.Invalid)
            {
                return new SyntaxError(token.Start, token.Length, token.Error!);
            }

            // At the end there's nothing to underline, so the last character is.
            var (start, length) = token.Kind == GraphQLTokenKind.End ? (Math.Max(0, _text.Length - 1), _text.Length == 0 ? 0 : 1) : (token.Start, token.Length);
            return new SyntaxError(start, length, $"Expected {expected}, found {Describe(_text, token)}.");
        }

        private GraphQLToken Expect(GraphQLTokenKind kind, string expected)
        {
            if (!Is(kind))
            {
                throw Unexpected(expected);
            }

            return Advance();
        }

        private bool Skip(GraphQLTokenKind kind)
        {
            if (!Is(kind))
            {
                return false;
            }

            Advance();
            return true;
        }

        private GraphQLName Name(string expected = "a name")
        {
            var token = Expect(GraphQLTokenKind.Name, expected);
            return new GraphQLName(TextOf(token), token.Start, token.End);
        }

        public GraphQLDocument Document()
        {
            var definitions = new List<GraphQLDefinition>();
            do
            {
                definitions.Add(Definition());
            }
            while (!Is(GraphQLTokenKind.End));

            return new GraphQLDocument(definitions);
        }

        private GraphQLDefinition Definition()
        {
            if (Is(GraphQLTokenKind.BraceLeft))
            {
                var brace = Peek;
                var selections = SelectionSet();
                return new GraphQLOperation(GraphQLOperationType.Query, null, [], [], selections, new GraphQLName("{", brace.Start, brace.End), brace.Start, LastEnd);
            }

            if (Is(GraphQLTokenKind.Name))
            {
                switch (TextOf(Peek))
                {
                    case "query":
                    case "mutation":
                    case "subscription":
                        return Operation();
                    case "fragment":
                        return Fragment();
                    case var word when TypeSystemKeywords.Contains(word):
                        throw new SyntaxError(Peek.Start, Peek.Length, $"A '{word}' definition belongs in a schema, not a request: write operations (query, mutation, subscription) and fragments here.");
                    default:
                        break;
                }
            }

            throw Unexpected("'query', 'mutation', 'subscription', 'fragment', or '{'");
        }

        private GraphQLOperation Operation()
        {
            var keywordToken = Advance();
            var keyword = new GraphQLName(TextOf(keywordToken), keywordToken.Start, keywordToken.End);
            var type = keyword.Value switch
            {
                "mutation" => GraphQLOperationType.Mutation,
                "subscription" => GraphQLOperationType.Subscription,
                _ => GraphQLOperationType.Query,
            };
            var name = Is(GraphQLTokenKind.Name) ? Name() : null;
            var variables = VariableDefinitions();
            var directives = Directives(isConst: false);
            var selections = SelectionSet();
            return new GraphQLOperation(type, name, variables, directives, selections, keyword, keywordToken.Start, LastEnd);
        }

        private List<GraphQLVariableDefinition> VariableDefinitions()
        {
            var definitions = new List<GraphQLVariableDefinition>();
            if (!Skip(GraphQLTokenKind.ParenLeft))
            {
                return definitions;
            }

            do
            {
                var dollar = Expect(GraphQLTokenKind.Dollar, "a variable ('$name')");
                var name = Name("the variable's name after '$'");
                Expect(GraphQLTokenKind.Colon, "':' and the variable's type");
                var type = Type();
                var defaultValue = Skip(GraphQLTokenKind.Equals) ? Value(isConst: true) : null;
                var directives = Directives(isConst: true);
                definitions.Add(new GraphQLVariableDefinition(new GraphQLName(name.Value, dollar.Start, name.End), type, defaultValue, directives));
            }
            while (!Skip(GraphQLTokenKind.ParenRight));

            return definitions;
        }

        private GraphQLTypeNode Type()
        {
            GraphQLTypeNode type;
            if (Is(GraphQLTokenKind.BracketLeft))
            {
                var open = Advance();
                var item = Type();
                Expect(GraphQLTokenKind.BracketRight, "']'");
                type = new GraphQLListTypeNode(item, open.Start, LastEnd);
            }
            else
            {
                type = new GraphQLNamedTypeNode(Name("a type"));
            }

            return Skip(GraphQLTokenKind.Bang) ? new GraphQLNonNullTypeNode(type, type.Start, LastEnd) : type;
        }

        private GraphQLFragmentDefinition Fragment()
        {
            var start = Advance().Start;
            if (IsKeyword("on"))
            {
                throw new SyntaxError(Peek.Start, Peek.Length, "A fragment can't be named 'on': name it, then write 'on' and its type.");
            }

            var name = Name("the fragment's name");
            if (!IsKeyword("on"))
            {
                throw Unexpected("'on' and the fragment's type");
            }

            Advance();
            var typeCondition = Name("the fragment's type after 'on'");
            var directives = Directives(isConst: false);
            var selections = SelectionSet();
            return new GraphQLFragmentDefinition(name, typeCondition, directives, selections, start, LastEnd);
        }

        private GraphQLSelectionSet SelectionSet()
        {
            var open = Expect(GraphQLTokenKind.BraceLeft, "'{'");
            var selections = new List<GraphQLSelection>();
            do
            {
                selections.Add(Selection());
            }
            while (!Skip(GraphQLTokenKind.BraceRight));

            return new GraphQLSelectionSet(selections, open.Start, LastEnd);
        }

        private GraphQLSelection Selection()
        {
            if (Is(GraphQLTokenKind.Spread))
            {
                var start = Advance().Start;
                if (Is(GraphQLTokenKind.Name) && !IsKeyword("on"))
                {
                    var name = Name();
                    return new GraphQLFragmentSpread(name, Directives(isConst: false), start, LastEnd);
                }

                GraphQLName? typeCondition = null;
                if (IsKeyword("on"))
                {
                    Advance();
                    typeCondition = Name("a type after 'on'");
                }

                var directives = Directives(isConst: false);
                if (!Is(GraphQLTokenKind.BraceLeft))
                {
                    throw Unexpected(typeCondition is null ? "a fragment's name, 'on', or '{' after '...'" : "'{'");
                }

                return new GraphQLInlineFragment(typeCondition, directives, SelectionSet(), start, LastEnd);
            }

            if (!Is(GraphQLTokenKind.Name))
            {
                throw Unexpected(Is(GraphQLTokenKind.BraceRight) && _tokens[_index - 1].Kind == GraphQLTokenKind.BraceLeft ? "a field: a selection set can't be empty" : "a field or '...'");
            }

            var first = Name();
            GraphQLName? alias = null;
            var fieldName = first;
            if (Skip(GraphQLTokenKind.Colon))
            {
                alias = first;
                fieldName = Name("the field's name after its alias");
            }

            var arguments = Arguments(isConst: false);
            var fieldDirectives = Directives(isConst: false);
            var selectionSet = Is(GraphQLTokenKind.BraceLeft) ? SelectionSet() : null;
            return new GraphQLField(alias, fieldName, arguments, fieldDirectives, selectionSet, first.Start, LastEnd);
        }

        private List<GraphQLArgument> Arguments(bool isConst)
        {
            var arguments = new List<GraphQLArgument>();
            if (!Skip(GraphQLTokenKind.ParenLeft))
            {
                return arguments;
            }

            do
            {
                var name = Name("an argument's name");
                Expect(GraphQLTokenKind.Colon, $"':' and a value for '{name.Value}'");
                arguments.Add(new GraphQLArgument(name, Value(isConst)));
            }
            while (!Skip(GraphQLTokenKind.ParenRight));

            return arguments;
        }

        private List<GraphQLDirective> Directives(bool isConst)
        {
            var directives = new List<GraphQLDirective>();
            while (Is(GraphQLTokenKind.At))
            {
                var at = Advance();
                var name = Name("a directive's name after '@'");
                directives.Add(new GraphQLDirective(new GraphQLName(name.Value, at.Start, name.End), Arguments(isConst)));
            }

            return directives;
        }

        private GraphQLValue Value(bool isConst)
        {
            var token = Peek;
            switch (token.Kind)
            {
                case GraphQLTokenKind.Dollar:
                    if (isConst)
                    {
                        throw new SyntaxError(token.Start, token.Length, "A variable can't be used here: a default value must be written out.");
                    }

                    Advance();
                    var name = Name("the variable's name after '$'");
                    return new GraphQLVariableValue(name, token.Start, name.End);
                case GraphQLTokenKind.IntValue:
                case GraphQLTokenKind.FloatValue:
                    Advance();
                    return new GraphQLNumberValue(TextOf(token), token.Kind == GraphQLTokenKind.FloatValue, token.Start, token.End);
                case GraphQLTokenKind.StringValue:
                case GraphQLTokenKind.BlockStringValue:
                    Advance();
                    return new GraphQLStringValue(GraphQLLexer.StringValue(_text, token), token.Start, token.End);
                case GraphQLTokenKind.Placeholder:
                    Advance();
                    return new GraphQLPlaceholderValue(TextOf(token), token.Start, token.End);
                case GraphQLTokenKind.Name:
                    Advance();
                    return TextOf(token) switch
                    {
                        "true" => new GraphQLBooleanValue(true, token.Start, token.End),
                        "false" => new GraphQLBooleanValue(false, token.Start, token.End),
                        "null" => new GraphQLNullValue(token.Start, token.End),
                        var word => new GraphQLEnumValueNode(word, token.Start, token.End),
                    };
                case GraphQLTokenKind.BracketLeft:
                    {
                        Advance();
                        var items = new List<GraphQLValue>();
                        while (!Skip(GraphQLTokenKind.BracketRight))
                        {
                            items.Add(Value(isConst));
                        }

                        return new GraphQLListValue(items, token.Start, LastEnd);
                    }

                case GraphQLTokenKind.BraceLeft:
                    {
                        Advance();
                        var fields = new List<GraphQLObjectField>();
                        while (!Skip(GraphQLTokenKind.BraceRight))
                        {
                            var field = Name("an input field's name or '}'");
                            Expect(GraphQLTokenKind.Colon, $"':' and a value for '{field.Value}'");
                            fields.Add(new GraphQLObjectField(field, Value(isConst)));
                        }

                        return new GraphQLObjectValue(fields, token.Start, LastEnd);
                    }

                default:
                    throw Unexpected("a value");
            }
        }
    }
}

/// <summary>Lines and columns, as the editor shows them: from 1, counting UTF-16 characters, a line ending at '\n', '\r\n', or a lone '\r'.</summary>
public sealed class GraphQLText
{
    private readonly List<int> _lineStarts = [0];

    public GraphQLText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                _lineStarts.Add(i + 1);
            }
        }
    }

    /// <summary>A diagnostic at <paramref name="start"/> in <paramref name="text"/>.</summary>
    public static GraphQLDiagnostic Diagnostic(string text, int start, int length, string message) => new GraphQLText(text).Diagnostic(start, length, message);

    public GraphQLDiagnostic Diagnostic(int start, int length, string message)
    {
        var index = _lineStarts.BinarySearch(start);
        var line = index >= 0 ? index : ~index - 1;
        return new GraphQLDiagnostic(start, length, line + 1, start - _lineStarts[line] + 1, message);
    }
}
