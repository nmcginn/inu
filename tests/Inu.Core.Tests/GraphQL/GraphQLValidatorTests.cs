using Inu.Core.GraphQL;
using Inu.Testing;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M12's inline errors: each problem with its line, column, and the characters it's about, in
/// graphql-js's words, against the Hot Chocolate fixture's schema or none.
/// </summary>
public sealed class GraphQLValidatorTests
{
    private static async Task<List<string>> Problems(string query, bool withSchema = true) =>
        [.. GraphQLValidator.Validate(query, withSchema ? await GraphQLFixtureServer.SchemaAsync() : null).Select(d => d.ToString())];

    /// <summary>What each problem underlines.</summary>
    private static async Task<List<string>> Marked(string query, bool withSchema = true) =>
        [.. GraphQLValidator.Validate(query, withSchema ? await GraphQLFixtureServer.SchemaAsync() : null).Select(d => query.Substring(d.Start, d.Length))];

    [Fact]
    public async Task A_valid_query_against_the_schema_has_no_problems()
    {
        const string query = """
            # A comment, a BOM-free query, every kind of selection.
            query Users($filter: UserFilter, $first: Int = 5, $withPosts: Boolean!) {
              users(filter: $filter, first: $first, active: true) {
                ...UserParts
                posts(first: 2) @include(if: $withPosts) { id title tags }
              }
              search(text: "ünïcode ✓") {
                __typename
                ... on Post { title author { name } }
                ... on Node { id }
              }
              byRole: users(filter: { role: ADMIN, ids: ["1", 2] }) { id }
            }

            fragment UserParts on User { id name role }

            mutation Create { createUser(input: { name: "a", role: EDITOR }) { id } }
            """;
        Assert.Empty(await Problems(query));
        Assert.Empty(await Problems(query, withSchema: false));
    }

    [Fact]
    public async Task An_empty_query_or_one_with_only_comments_isnt_an_error()
    {
        Assert.Empty(await Problems(""));
        Assert.Empty(await Problems("  \n\t,,\n# nothing yet\n"));
    }

    [Fact]
    public async Task A_syntax_error_is_the_only_problem_and_says_where_it_is()
    {
        Assert.Equal(["2:8 Expected an argument's name, found '}'."], await Problems("{\n  user(}\n}"));
        Assert.Equal(["1:8 Expected a field: a selection set can't be empty, found '}'."], await Problems("{ me { } }"));
        Assert.Equal(["1:7 Expected '{', found the end of the query."], await Problems("query Q"));
        Assert.Equal(["1:1 A 'type' definition belongs in a schema, not a request: write operations (query, mutation, subscription) and fragments here."], await Problems("type User { id: ID }"));
    }

    [Fact]
    public async Task A_lexical_error_says_what_isnt_graphql()
    {
        Assert.Equal(["1:6 Unterminated string: close it with '\"' on the same line, or use a \"\"\"block string\"\"\"."], await Problems("{ me(\"oops\n) }"));
        Assert.Equal(["1:20 Invalid number: a number can't start with 0 followed by another digit."], await Problems("{ users(first: 10, 01) { id } }"));
        Assert.Equal(["1:6 Unexpected character '%'."], await Problems("{ me %{ id } }"));
        Assert.Equal(["1:6 Unexpected '.': did you mean '...'?"], await Problems("{ me ..User }"));
    }

    [Fact]
    public async Task Columns_count_utf16_characters_as_the_editor_does_and_every_line_ending_counts()
    {
        Assert.Equal(["2:13 Cannot query field \"nope\" on type \"Query\". Did you mean \"node\"?"], await Problems("# ✓ü\n{ me { id } nope }"));
        Assert.Equal(["3:3 Cannot query field \"nope\" on type \"Query\". Did you mean \"node\"?"], await Problems("# ✓ü 😀\r\n{\r  nope\n}"));
    }

    [Fact]
    public async Task An_unknown_field_is_marked_on_its_name_with_the_nearest_fields_suggested()
    {
        Assert.Equal(["1:8 Cannot query field \"nam\" on type \"User\". Did you mean \"name\"?"], await Problems("{ me { nam } }"));
        Assert.Equal(["nam"], await Marked("{ me { nam } }"));
        Assert.Equal(["1:3 Cannot query field \"usrs\" on type \"Query\". Did you mean \"users\" or \"user\"?"], await Problems("{ usrs { id } }"));
        Assert.Equal(["1:37 Cannot query field \"title\" on type \"SearchResult\"."], await Problems("{ search(text: \"a\") { __typename    title } }"));
    }

    [Fact]
    public async Task A_leaf_with_a_selection_and_an_object_without_one_are_marked()
    {
        Assert.Equal(["1:13 Field \"name\" must not have a selection since type \"String!\" has no subfields."], await Problems("{ me { name { x } } }"));
        Assert.Equal(["1:3 Field \"me\" of type \"User\" must have a selection of subfields. Did you mean \"me { ... }\"?"], await Problems("{ me }"));
    }

    [Fact]
    public async Task An_unknown_argument_and_a_missing_required_one_are_marked()
    {
        Assert.Equal(["1:8 Unknown argument \"idd\" on field \"Query.user\". Did you mean \"id\"?"], await Problems("{ user(idd: 1, id: 2) { id } }"));
        Assert.Equal(["1:3 Field \"user\" argument \"id\" of type \"ID!\" is required, but it was not provided."], await Problems("{ user { id } }"));
        Assert.Equal(["1:15 There can be only one argument named \"id\"."], await Problems("{ user(id: 1, id: 2) { id } }"));
    }

    [Fact]
    public async Task Literal_values_are_checked_against_their_types()
    {
        Assert.Equal(["1:25 Value \"ADMN\" does not exist in \"Role\" enum. Did you mean \"ADMIN\"?"], await Problems("{ users(filter: { role: ADMN }) { id } }"));
        Assert.Equal(["1:25 Enum \"Role\" cannot represent non-enum value: \"ADMIN\". Did you mean the enum value \"ADMIN\"?"], await Problems("{ users(filter: { role: \"ADMIN\" }) { id } }"));
        Assert.Equal(["1:16 Int cannot represent non-integer value: \"5\"."], await Problems("{ users(first: \"5\") { id } }"));
        Assert.Equal(["1:16 Int cannot represent non 32-bit signed integer value: 99999999999."], await Problems("{ users(first: 99999999999) { id } }"));
        Assert.Equal(["1:17 Boolean cannot represent a non boolean value: 1."], await Problems("{ users(active: 1) { id } }"));
        Assert.Equal(["1:12 ID cannot represent a non-string and non-integer value: 1.5."], await Problems("{ user(id: 1.5) { id } }"));
        Assert.Equal(["1:16 String cannot represent a non string value: 5."], await Problems("{ search(text: 5) { __typename } }"));
        Assert.Equal(["1:12 Expected value of type \"ID!\", found null."], await Problems("{ user(id: null) { id } }"));
        Assert.Equal(["1:33 Expected value of type \"ID!\", found null."], await Problems("{ users(filter: { ids: [\"1\", 2, null] }) { id } }"));
    }

    [Fact]
    public async Task An_input_object_is_checked_for_unknown_duplicated_and_missing_fields()
    {
        Assert.Equal(["1:19 Field \"rol\" is not defined by type \"UserFilter\". Did you mean \"role\"?"], await Problems("{ users(filter: { rol: ADMIN }) { id } }"));
        Assert.Equal(["1:32 There can be only one input field named \"role\"."], await Problems("{ users(filter: { role: ADMIN, role: EDITOR }) { id } }"));
        Assert.Equal(["1:30 Field \"CreateUserInput.name\" of required type \"String!\" was not provided."], await Problems("mutation { createUser(input: { email: \"a\" }) { id } }"));
        Assert.Equal(["1:17 Expected value of type \"UserFilter\", found \"x\"."], await Problems("{ users(filter: \"x\") { id } }"));
    }

    [Fact]
    public async Task One_value_where_a_list_is_expected_is_a_list_of_one()
    {
        Assert.Empty(await Problems("{ users(filter: { ids: \"1\" }) { id } }"));
        Assert.Equal(["1:24 ID cannot represent a non-string and non-integer value: true."], await Problems("{ users(filter: { ids: true }) { id } }"));
    }

    [Fact]
    public async Task A_custom_scalar_or_a_bruno_variable_takes_any_value()
    {
        Assert.Empty(await Problems("{ user(id: {{userId}}) { id } users(first: {{count}}, filter: {{filter}}) { id } }"));
        Assert.Empty(await Problems("{ user(id: \"{{userId}}\") { id } }"));
    }

    [Fact]
    public async Task Fragments_are_checked_for_unknown_unused_duplicate_and_cyclic_ones()
    {
        Assert.Equal(["1:11 Unknown fragment \"UserPart\". Did you mean \"UserParts\"?", "2:10 Fragment \"UserParts\" is never used."], await Problems("{ me { ...UserPart } }\nfragment UserParts on User { id }"));
        Assert.Equal(["2:10 Fragment \"Unused\" is never used."], await Problems("{ me { id } }\nfragment Unused on User { id }"));
        Assert.Equal(["3:10 There can be only one fragment named \"P\"."], await Problems("{ me { ...P } }\nfragment P on User { id }\nfragment P on User { name }"));
        Assert.Equal(["3:35 Cannot spread fragment \"A\" within itself via \"B\"."], await Problems("{ me { ...A } }\nfragment A on User { friends { ...B } }\nfragment B on User { friends { ...A } }"));
        Assert.Equal(["2:35 Cannot spread fragment \"A\" within itself."], await Problems("{ me { ...A } }\nfragment A on User { friends { ...A } }"));
    }

    [Fact]
    public async Task A_fragment_on_a_type_that_cant_apply_is_marked_where_its_spread()
    {
        Assert.Equal(["1:11 Fragment \"P\" cannot be spread here as objects of type \"User\" can never be of type \"Post\"."], await Problems("{ me { ...P } }\nfragment P on Post { id }"));
        Assert.Equal(["1:15 Fragment cannot be spread here as objects of type \"User\" can never be of type \"Post\"."], await Problems("{ me { ... on Post { id } } }"));
        Assert.Equal(["1:15 Unknown type \"Usr\". Did you mean \"User\"?"], await Problems("{ me { ... on Usr { id } } }"));
        Assert.Equal(["2:15 Fragment cannot condition on non composite type \"Role\"."], await Problems("{ me { ...P } }\nfragment P on Role { id }"));
    }

    [Fact]
    public async Task Variables_are_checked_for_undefined_unused_duplicate_and_wrongly_typed_ones_through_fragments()
    {
        Assert.Equal(["1:20 Variable \"$id\" is not defined by operation \"Q\"."], await Problems("query Q { user(id: $id) { id } }"));
        Assert.Equal(["1:9 Variable \"$unused\" is never used in operation \"Q\"."], await Problems("query Q($unused: Int) { me { id } }"));
        Assert.Equal(["1:18 There can be only one variable named \"$a\"."], await Problems("query Q($a: Int, $a: Int) { users(first: $a) { id } }"));
        Assert.Equal(["1:33 Variable \"$id\" of type \"String\" used in position expecting type \"ID!\"."], await Problems("query Q($id: String) { user(id: $id) { id } }"));
        Assert.Equal(["3:35 Variable \"$n\" is not defined by operation \"Q\"."], await Problems("query Q { me { ...P } }\n\nfragment P on User { posts(first: $n) { id } }"));
        Assert.Equal(["1:9 Variable \"$u\" is never used in operation \"Q\".", "1:13 Variable \"$u\" cannot be non-input type \"User\"."], await Problems("query Q($u: User) { me { id } }"));
        Assert.Equal(["1:13 Unknown type \"UsrFilter\". Did you mean \"UserFilter\"?"], await Problems("query Q($u: UsrFilter) { users(filter: $u) { id } }"));
    }

    [Fact]
    public async Task A_nullable_variable_with_a_default_can_go_where_a_non_null_value_is_expected()
    {
        Assert.Empty(await Problems("query Q($id: ID = \"1\") { user(id: $id) { id } }"));
        Assert.Empty(await Problems("query Q($f: Int) { users(first: $f) { id } }"));
        Assert.Empty(await Problems("query Q($ids: [ID!]!) { users(filter: { ids: $ids }) { id } }"));
        Assert.Equal(["1:36 Variable \"$id\" of type \"ID\" used in position expecting type \"ID!\"."], await Problems("query Q($id: ID = null) { user(id: $id) { id } }"));
    }

    [Fact]
    public async Task Operations_are_checked_for_names_and_roots_the_schema_lacks()
    {
        Assert.Equal(["1:1 This anonymous operation must be the only defined operation."], await Problems("{ me { id } }\nquery Q { me { id } }"));
        Assert.Equal(["2:7 There can be only one operation named \"Q\"."], await Problems("query Q { me { id } }\nquery Q { me { name } }"));
        Assert.Equal(["1:1 Schema is not configured to execute subscription operation: this server takes no subscriptions."], await Problems("subscription S { changed { id } }"));
    }

    [Fact]
    public async Task Directives_are_checked_for_their_name_where_they_go_and_their_arguments()
    {
        Assert.Equal(["1:6 Unknown directive \"@includ\". Did you mean \"@include\"?"], await Problems("{ me @includ(if: true) { id } }"));
        Assert.Equal(["1:6 Directive \"@deprecated\" may not be used on FIELD."], await Problems("{ me @deprecated { id } }"));
        Assert.Equal(["1:6 Directive \"@skip\" argument \"if\" of type \"Boolean!\" is required, but it was not provided."], await Problems("{ me @skip { id } }"));
    }

    [Fact]
    public async Task Without_a_schema_only_the_documents_own_rules_apply()
    {
        Assert.Empty(await Problems("{ anything(at: ALL) { goes } }", withSchema: false));
        Assert.Equal(["1:6 Unknown fragment \"P\"."], await Problems("{ ...P }", withSchema: false));
        Assert.Equal(["1:16 Variable \"$x\" is not defined."], await Problems("{ anything(at: $x) }", withSchema: false));
    }

    [Theory]
    [InlineData("usr", new[] { "user", "users" }, new[] { "user", "users" })]
    [InlineData("NAME", new[] { "name", "email" }, new[] { "name" })]
    [InlineData("ab", new[] { "ba", "xyz" }, new[] { "ba" })]
    [InlineData("completelydifferent", new[] { "name" }, new string[0])]
    public void Suggestions_are_the_options_within_graphql_js_s_distance(string input, string[] options, string[] expected)
    {
        Assert.Equal(expected, GraphQLValidator.Suggestions(input, options));
    }
}
