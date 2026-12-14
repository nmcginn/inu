using Inu.Core.GraphQL;

namespace Inu.Core.Tests.GraphQL;

/// <summary>INU's GraphQL lexer and parser (decision 137), held to Hot Chocolate's parser over a corpus of queries.</summary>
public sealed class GraphQLParserTests
{
    private static List<(GraphQLTokenKind Kind, string Text)> Tokens(string text) =>
        [.. GraphQLLexer.Tokenize(text).Where(t => t.Kind != GraphQLTokenKind.End).Select(t => (t.Kind, text[t.Start..t.End]))];

    [Fact]
    public void The_lexer_reads_every_kind_of_token_and_skips_commas_spaces_and_a_bom()
    {
        Assert.Equal(
            [
                (GraphQLTokenKind.Name, "query"), (GraphQLTokenKind.ParenLeft, "("), (GraphQLTokenKind.Dollar, "$"), (GraphQLTokenKind.Name, "a"),
                (GraphQLTokenKind.Colon, ":"), (GraphQLTokenKind.BracketLeft, "["), (GraphQLTokenKind.Name, "Int"), (GraphQLTokenKind.Bang, "!"),
                (GraphQLTokenKind.BracketRight, "]"), (GraphQLTokenKind.Equals, "="), (GraphQLTokenKind.FloatValue, "-1.5e3"), (GraphQLTokenKind.ParenRight, ")"),
                (GraphQLTokenKind.At, "@"), (GraphQLTokenKind.Name, "x"), (GraphQLTokenKind.BraceLeft, "{"), (GraphQLTokenKind.Spread, "..."),
                (GraphQLTokenKind.Name, "on"), (GraphQLTokenKind.Name, "T"), (GraphQLTokenKind.Pipe, "|"), (GraphQLTokenKind.Amp, "&"),
                (GraphQLTokenKind.IntValue, "0"), (GraphQLTokenKind.StringValue, "\"s\\\"\\u00e9\""), (GraphQLTokenKind.BlockStringValue, "\"\"\"b\n\\\"\"\"c\"\"\""),
                (GraphQLTokenKind.Comment, "# c"), (GraphQLTokenKind.Placeholder, "{{baseUrl}}"), (GraphQLTokenKind.BraceRight, "}"),
            ],
            Tokens("\uFEFFquery($a: [Int!] = -1.5e3) @x {,,... on T | & 0 \"s\\\"\\u00e9\" \"\"\"b\n\\\"\"\"c\"\"\" # c\n{{baseUrl}} }"));
    }

    [Theory]
    [InlineData("01", "Invalid number: a number can't start with 0 followed by another digit.")]
    [InlineData("1.", "Invalid number: a '.' in a number must be followed by a digit.")]
    [InlineData("1e", "Invalid number: an exponent must be followed by a digit.")]
    [InlineData("12abc", "Invalid number: 'a' can't follow a number.")]
    [InlineData("-x", "Invalid number: a '-' must be followed by a digit.")]
    [InlineData("\"a\\q\"", "Invalid escape in a string: '\\q'.")]
    [InlineData("\"\\u12\"", "Invalid escape in a string: \\u takes four hexadecimal digits.")]
    [InlineData("\"open", "Unterminated string: close it with '\"' on the same line, or use a \"\"\"block string\"\"\".")]
    [InlineData("\"\"\"open", "Unterminated block string: close it with \"\"\".")]
    [InlineData("%", "Unexpected character '%'.")]
    [InlineData("😀", "Unexpected character '😀'.")]
    public void What_isnt_a_token_is_one_invalid_token_saying_why(string text, string error)
    {
        var token = GraphQLLexer.Tokenize(text)[0];
        Assert.Equal(GraphQLTokenKind.Invalid, token.Kind);
        Assert.Equal(error, token.Error);
        Assert.Equal(text.Length, token.End);
    }

    [Fact]
    public void A_braces_pair_is_a_bruno_variable_only_when_it_closes_on_its_line()
    {
        Assert.Equal(GraphQLTokenKind.Placeholder, Tokens("{{process.env.TOKEN}}")[0].Kind);
        Assert.Equal([GraphQLTokenKind.BraceLeft, GraphQLTokenKind.BraceLeft, GraphQLTokenKind.Name], Tokens("{{a\n}}").Take(3).Select(t => t.Kind));
        Assert.Equal([GraphQLTokenKind.BraceLeft, GraphQLTokenKind.BraceLeft, GraphQLTokenKind.BraceRight, GraphQLTokenKind.BraceRight], Tokens("{{}}").Select(t => t.Kind));
    }

    [Fact]
    public void String_values_have_their_escapes_applied_and_block_strings_their_indentation_taken_out()
    {
        const string text = "\"a\\n\\u00e9\\\"\" \"\"\"\n    first\n      second\n    \\\"\"\"\n  \"\"\"";
        var tokens = GraphQLLexer.Tokenize(text);
        Assert.Equal("a\né\"", GraphQLLexer.StringValue(text, tokens[0]));
        Assert.Equal("first\n  second\n\"\"\"", GraphQLLexer.StringValue(text, tokens[1]));
    }

    [Fact]
    public void A_document_reads_into_operations_and_fragments_with_where_each_name_is()
    {
        const string text = "query Q($id: ID! = \"1\") { a: user(id: $id) @skip(if: false) { ...F ... on User { id } } }\nfragment F on User { name }";
        var result = GraphQLParser.Parse(text);
        Assert.Null(result.Error);
        var operation = Assert.IsType<GraphQLOperation>(result.Document!.Definitions[0]);
        Assert.Equal("Q", operation.Name!.Value);
        Assert.Equal("$id", text[operation.Variables[0].Variable.Start..operation.Variables[0].Variable.End]);
        Assert.Equal("ID!", operation.Variables[0].Type.ToString());
        var field = Assert.IsType<GraphQLField>(operation.SelectionSet.Selections[0]);
        Assert.Equal(("a", "user"), (field.Alias!.Value, field.Name.Value));
        Assert.Equal("@skip", text[field.Directives[0].Name.Start..field.Directives[0].Name.End]);
        Assert.IsType<GraphQLFragmentSpread>(field.SelectionSet!.Selections[0]);
        Assert.Equal("User", Assert.IsType<GraphQLInlineFragment>(field.SelectionSet.Selections[1]).TypeCondition!.Value);
        Assert.Equal("F", Assert.IsType<GraphQLFragmentDefinition>(result.Document.Definitions[1]).Name.Value);
    }

    /// <summary>Queries both parsers must agree on: the ones that read, and the ones that don't.</summary>
    public static TheoryData<string> Corpus() =>
    [
        "{ a }",
        "query { a }",
        "query Q { a b c }",
        "query Q($a: Int = 1, $b: [String!]! = [\"x\"], $c: In = { a: [1, 2.5, true, null, ENUM, \"s\"] }) { a }",
        "mutation M { a(x: 1) { b } }",
        "subscription S { a }",
        "{ a: b(c: $d, e: [$f]) @g(h: $i) { ...J ... on K { l } ... @m { n } } }",
        "fragment F on T @d { a }",
        "{ a(s: \"\"\"block\n  string\"\"\") }",
        "# only a comment\n{ a } # and another",
        "query Q($v: ID @dir) { a }",
        "{ a(o: {}) b(l: []) }",
        "{ a(f: -0.5E-10, i: -0) }",
        "{ a(",
        "{ a(b) }",
        "{ a(b:) }",
        "query Q($a) { a }",
        "query Q($a: Int = $b) { a }",
        "fragment on on T { a }",
        "fragment F T { a }",
        "{ ...on }",
        "{ ... }",
        "{ a } }",
        "{ a(x: 01) }",
        "{ a(x: 1.) }",
        "{ a(x: \"unterminated) }",
        "{ a(x: \"\\x\") }",
        "{ a @ }",
        "query",
        "{ a { b }",
        "{ a(x: { b: }) }",
        "{ a(x: [1 2 3]) }",
    ];

    [Theory]
    [MemberData(nameof(Corpus))]
    public void It_reads_exactly_what_hot_chocolates_parser_reads(string query)
    {
        bool hotChocolateReads;
        try
        {
            HotChocolate.Language.Utf8GraphQLParser.Parse(query);
            hotChocolateReads = true;
        }
        catch (HotChocolate.Language.SyntaxException)
        {
            hotChocolateReads = false;
        }

        var result = GraphQLParser.Parse(query);
        Assert.True(hotChocolateReads == (result.Error is null), $"Hot Chocolate {(hotChocolateReads ? "reads" : "refuses")} it; INU says {result.Error?.ToString() ?? "it reads"}.");
    }

    /// <summary>
    /// Where Hot Chocolate reads more than the October 2021 spec allows, INU refuses as the spec
    /// and graphql-js (Bruno's parser) do: an empty selection set, empty variable parentheses, and a
    /// description on an operation.
    /// </summary>
    [Theory]
    [InlineData("{ }", "1:3 Expected a field: a selection set can't be empty, found '}'.")]
    [InlineData("query Q() { a }", "1:9 Expected a variable ('$name'), found ')'.")]
    [InlineData("\"\"\"description\"\"\" { a }", "1:1 Expected 'query', 'mutation', 'subscription', 'fragment', or '{', found a string.")]
    public void Where_hot_chocolate_reads_beyond_the_spec_INU_refuses_as_graphql_js_does(string query, string error)
    {
        HotChocolate.Language.Utf8GraphQLParser.Parse(query);
        Assert.Equal(error, GraphQLParser.Parse(query).Error?.ToString());
    }
}
