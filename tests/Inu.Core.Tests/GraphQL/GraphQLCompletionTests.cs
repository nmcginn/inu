using Inu.Core.GraphQL;
using Inu.Testing;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M12's completion, asserted at fixed cursor positions against the Hot Chocolate fixture's schema
/// (PLAN's testing strategy): <c>|</c> marks the caret in each query.
/// </summary>
public sealed class GraphQLCompletionTests
{
    private static async Task<GraphQLCompletion> At(string marked, bool withSchema = true)
    {
        var offset = marked.IndexOf('|', StringComparison.Ordinal);
        Assert.True(offset >= 0, "the query marks the caret with '|'");
        var text = marked.Remove(offset, 1);
        return GraphQLCompletions.At(text, offset, withSchema ? await GraphQLFixtureServer.SchemaAsync() : null);
    }

    private static async Task<List<string>> Labels(string marked, bool withSchema = true) =>
        [.. (await At(marked, withSchema)).Items.Select(i => i.Label)];

    [Fact]
    public async Task The_query_roots_fields_are_suggested_in_the_shorthand_and_a_named_query()
    {
        string[] root = ["me", "user", "users", "node", "search", "__typename"];
        Assert.Equal(root, await Labels("{ | }"));
        Assert.Equal(root, await Labels("query Q { | }"));
        Assert.Equal(root, await Labels("query Q($id: ID!) @include(if: true) {\n  |\n}"));
    }

    [Fact]
    public async Task A_mutations_root_fields_are_the_mutation_types()
    {
        Assert.Equal(["createUser", "deleteUser", "__typename"], await Labels("mutation { | }"));
    }

    [Fact]
    public async Task A_word_begun_narrows_the_suggestions_and_is_what_a_choice_replaces()
    {
        var completion = await At("{ us| }");
        Assert.Equal(["user", "users"], completion.Items.Select(i => i.Label));
        Assert.Equal(2, completion.ReplaceStart);
        Assert.Equal(4, completion.ReplaceEnd);

        // The caret inside a word: what's before it narrows, case aside.
        Assert.Equal(["search"], await Labels("{ SEa|rch }"));

        // Then the names that hold it elsewhere.
        Assert.Equal(["search", "user", "users"], await Labels("{ se| }"));
    }

    [Fact]
    public async Task A_words_letters_elsewhere_in_a_name_come_after_the_ones_it_starts()
    {
        Assert.Equal(["name", "__typename", "username"], await Labels("{ me { am| } }"));
    }

    [Fact]
    public async Task Nested_fields_are_the_fields_of_the_parent_fields_type_through_lists_and_non_null()
    {
        string[] user = ["id", "name", "email", "role", "posts", "friends", "__typename", "username"];
        Assert.Equal(user, await Labels("{ me { | } }"));
        Assert.Equal(user, await Labels("{ users { | } }"));
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ me { posts(first: 2) { | } } }"));
        Assert.Equal(user, await Labels("{ me { posts { author { | } } } }"));
    }

    [Fact]
    public async Task An_aliased_field_is_completed_as_the_field_it_names()
    {
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ me { recent: posts { | } } }"));
    }

    [Fact]
    public async Task A_suggestion_carries_its_type_its_description_and_whether_its_deprecated()
    {
        var items = (await At("{ me { | } }")).Items;
        var posts = items.Single(i => i.Label == "posts");
        Assert.Equal(GraphQLCompletionKind.Field, posts.Kind);
        Assert.Equal("[Post!]!", posts.Detail);
        var me = (await At("{ | }")).Items.Single(i => i.Label == "me");
        Assert.Equal("The signed-in user.", me.Description);
        Assert.Equal("User", me.Detail);

        // Deprecated last, and said.
        Assert.True(items[^1] is { Label: "username", IsDeprecated: true });
    }

    [Fact]
    public async Task A_fields_arguments_are_suggested_inside_its_parentheses_less_the_ones_given()
    {
        Assert.Equal(["filter", "first", "active"], await Labels("{ users(|) { id } }"));
        Assert.Equal(["filter", "active"], await Labels("{ users(first: 2, |) { id } }"));
        var completion = await At("{ users(fi|) { id } }");
        Assert.Equal(["filter", "first"], completion.Items.Select(i => i.Label));
        Assert.Equal("UserFilter", completion.Items[0].Detail);
        Assert.Equal(["first", "after"], await Labels("{ me { posts(|) { id } } }"));
    }

    [Fact]
    public async Task Enum_values_are_suggested_where_an_enum_goes_in_arguments_objects_and_lists()
    {
        string[] roles = ["ADMIN", "EDITOR", "VIEWER", "GUEST"];
        Assert.Equal(roles, await Labels("{ users(filter: { role: | }) { id } }"));
        Assert.Equal(roles, await Labels("mutation { createUser(input: { name: \"a\", role: | }) { id } }"));
        Assert.Equal(["EDITOR"], await Labels("{ users(filter: { role: ED| }) { id } }"));
        var guest = (await At("{ users(filter: { role: | }) { id } }")).Items[^1];
        Assert.True(guest.IsDeprecated);
        Assert.Equal(GraphQLCompletionKind.EnumValue, guest.Kind);
    }

    [Fact]
    public async Task A_boolean_argument_suggests_true_and_false()
    {
        Assert.Equal(["true", "false"], await Labels("{ users(active: |) { id } }"));
    }

    [Fact]
    public async Task An_input_objects_fields_are_suggested_inside_its_braces_less_the_ones_given()
    {
        Assert.Equal(["role", "nameContains", "ids"], await Labels("{ users(filter: { | }) { id } }"));
        Assert.Equal(["nameContains", "ids"], await Labels("{ users(filter: { role: ADMIN, | }) { id } }"));
        Assert.Equal(["name", "email", "role"], await Labels("mutation { createUser(input: {|}) { id } }"));
    }

    [Fact]
    public async Task After_a_finished_argument_the_next_arguments_name_is_suggested_not_a_value()
    {
        Assert.Equal(["filter", "active"], await Labels("{ users(first: 10 |) { id } }"));
        Assert.Equal(["first", "active"], await Labels("{ users(filter: { ids: [\"1\", \"2\"] } |) { id } }"));
    }

    [Fact]
    public async Task Fragment_spreads_suggest_the_documents_fragments_that_can_apply_here_and_on()
    {
        const string fragments = """

            fragment UserParts on User { id name }
            fragment PostParts on Post { id title }
            fragment NodeParts on Node { id }
            """;
        Assert.Equal(["UserParts", "NodeParts", "on"], await Labels("{ me { ...| } }" + fragments));
        Assert.Equal(["UserParts", "PostParts", "NodeParts", "on"], await Labels("{ search(text: \"a\") { ...| } }" + fragments));
        var completion = await At("{ me { ...Us| } }" + fragments);
        Assert.Equal(["UserParts"], completion.Items.Select(i => i.Label));
        Assert.Equal("fragment on User", completion.Items[0].Detail);
        Assert.Equal(GraphQLCompletionKind.Fragment, completion.Items[0].Kind);
    }

    [Fact]
    public async Task A_fragment_isnt_suggested_inside_itself()
    {
        Assert.Equal(["Other", "on"], await Labels("fragment Self on User { friends { ...| } }\nfragment Other on User { id }"));
    }

    [Fact]
    public async Task An_inline_fragments_type_condition_suggests_the_types_that_can_apply_here()
    {
        Assert.Equal(["Node", "User", "Post", "SearchResult"], await Labels("{ search(text: \"a\") { ... on | } }"));
        Assert.Equal(["Node", "User", "SearchResult"], await Labels("{ me { ... on | } }"));
        Assert.Equal(["Post"], await Labels("{ node(id: 1) { ... on P| } }"));
    }

    [Fact]
    public async Task Inside_an_inline_fragment_the_fields_are_its_types()
    {
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ search(text: \"a\") { ... on Post { | } } }"));
        Assert.Equal(["id", "__typename"], await Labels("{ search(text: \"a\") { ... on Node { | } } }"));
        Assert.Equal(["__typename"], await Labels("{ search(text: \"a\") { | } }"));
    }

    [Fact]
    public async Task A_fragment_definitions_type_condition_and_its_fields_are_suggested()
    {
        Assert.Equal(["on"], await Labels("fragment Parts | "));
        Assert.Equal(["Node", "User", "Post", "SearchResult", "Query", "Mutation"], await Labels("fragment Parts on |"));
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("fragment Parts on Post { | }"));
    }

    [Fact]
    public async Task A_variables_type_suggests_input_types()
    {
        var labels = await Labels("query Q($filter: |) { users { id } }");
        Assert.Contains("UserFilter", labels);
        Assert.Contains("Role", labels);
        Assert.Contains("String", labels);
        Assert.DoesNotContain("User", labels);
        Assert.Equal(["UserFilter", "CreateUserInput"], await Labels("query Q($f: [Us|]) { users { id } }"));
    }

    [Fact]
    public async Task After_a_dollar_the_operations_variables_are_suggested_with_their_types()
    {
        var completion = await At("query Q($id: ID!, $ids: [ID!] = [\"1\"], $active: Boolean) { user(id: $|) { id } }");
        Assert.Equal(["id", "ids", "active"], completion.Items.Select(i => i.Label));
        Assert.Equal(["ID!", "[ID!]", "Boolean"], completion.Items.Select(i => i.Detail));
        Assert.Equal(["active"], await Labels("query Q($id: ID!, $active: Boolean) { users(active: $a|) { id } }"));

        // Naming a new variable suggests nothing.
        Assert.Empty(await Labels("query Q($|) { me { id } }"));
    }

    [Fact]
    public async Task Directives_are_suggested_after_an_at_for_where_they_can_go()
    {
        var onField = await Labels("{ me @| { id } }");
        Assert.Contains("include", onField);
        Assert.Contains("skip", onField);
        Assert.DoesNotContain("deprecated", onField);
        Assert.Equal(["if"], await Labels("{ me @include(|) { id } }"));
        Assert.Equal(["true", "false"], await Labels("{ me @skip(if: |) { id } }"));
    }

    [Fact]
    public async Task At_the_top_level_the_keywords_are_suggested_for_the_roots_the_schema_has()
    {
        Assert.Equal(["query", "mutation", "fragment"], await Labels("|"));
        Assert.Equal(["query", "mutation", "fragment"], await Labels("{ me { id } }\n|"));
        Assert.Equal(["query", "mutation", "subscription", "fragment"], await Labels("|", withSchema: false));
        Assert.Equal(["mutation"], await Labels("mu|"));
    }

    [Fact]
    public async Task Without_a_schema_only_what_the_document_itself_says_is_suggested()
    {
        Assert.Empty(await Labels("{ me { | } }", withSchema: false));
        Assert.Equal(["Parts", "on"], await Labels("{ me { ...| } }\nfragment Parts on User { id }", withSchema: false));
        Assert.Equal(["id"], await Labels("query Q($id: ID) { user(id: $|) { id } }", withSchema: false));
    }

    [Fact]
    public async Task Nothing_is_suggested_inside_a_string_a_comment_or_a_bruno_variable()
    {
        Assert.Empty(await Labels("{ search(text: \"us|\") { __typename } }"));
        Assert.Empty(await Labels("{ search(text: \"\"\"a\n us|\"\"\") { __typename } }"));
        Assert.Empty(await Labels("{ # me us|\n me { id } }"));
        Assert.Empty(await Labels("{ user(id: {{us|erId}}) { id } }"));
        Assert.Empty(await Labels("{ search(text: \"unterminated us|"));
    }

    [Fact]
    public async Task A_bruno_variable_where_a_value_goes_is_passed_over_like_any_value()
    {
        Assert.Equal(["filter", "active"], await Labels("{ users(first: {{count}}, |) { id } }"));
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ user(id: \"{{id}}\") { posts { | } } }"));
    }

    [Fact]
    public async Task Comments_and_unicode_before_the_caret_dont_move_the_suggestions()
    {
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("# ユーザー {{ }\n{ search(text: \"ünïcode ✓ \\u00e9\") { ... on Post { # a { comment\n | } } }"));
    }

    [Fact]
    public async Task A_half_typed_query_with_mistakes_before_the_caret_still_gets_suggestions()
    {
        // An unknown field, a stray character, and an argument with no value before it.
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ nope { x } % me { posts(first: ) { | "));
        Assert.Equal(["id", "title", "author", "tags", "__typename"], await Labels("{ me { posts { |"));
    }

    [Fact]
    public async Task Fields_of_an_unknown_field_suggest_nothing_rather_than_guess()
    {
        Assert.Empty(await Labels("{ nope { | } }"));
        Assert.Empty(await Labels("{ me { name { | } } }"));
    }
}
