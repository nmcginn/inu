using Inu.Core.GraphQL;
using Inu.Testing;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M32's schema documentation, against the Hot Chocolate fixture's schema: where F1 lands for a
/// list of caret positions, what each page lists, and what a search finds.
/// </summary>
public sealed class GraphQLDocsTests
{
    private const string Query = """
        query Users($filter: UserFilter, $first: Int = 5, $roles: [Role!]) @include(if: true) {
          me { id ...Who }
          people: users(filter: { role: ADMIN, ids: ["1"] }, first: $first) {
            name
            username
            posts(first: 2) { title author { role } }
          }
          search(text: "x") { ... on Post { tags } __typename }
          node(id: "1") @skip(if: false) { id }
          __schema { queryType { name } }
        }

        fragment Who on User { email }

        mutation Create { createUser(input: { name: "a", role: EDITOR }) { id } }
        """;

    /// <summary>
    /// Each needle is found in <see cref="Query"/> (the first time it appears after the one before),
    /// and the caret is put at the given character of it; where it lands is the expected place, or
    /// <c>null</c> when nothing there is documented.
    /// </summary>
    public static TheoryData<string, int, string?> Carets => new()
    {
        // The roots, by their keywords.
        { "query Users", 0, "Type Query" },
        { "mutation Create", 3, "Type Mutation" },
        // An operation's own name is the user's, not the schema's.
        { "Users(", 2, null },
        // A variable's type, inside a list and non-null too; and a variable where it's used.
        { "UserFilter", 4, "Type UserFilter" },
        { "Int = 5", 0, "Type Int" },
        { "Role!]", 2, "Type Role" },
        { "$first)", 0, "Type Int" },
        { "first)", 5, "Type Int" },
        // A directive, by its name or its '@', and its argument.
        { "@include", 0, "Directive include" },
        { "include", 3, "Directive include" },
        { "if: true", 0, "Directive include item if" },
        // Fields on the root and nested, by any of their characters, the end included.
        { "me {", 0, "Field Query me" },
        { "me {", 2, "Field Query me" },
        { "id ...Who", 1, "Field User id" },
        // A fragment spread: the type it's on.
        { "Who }", 1, "Type User" },
        // An alias: the field it asks for.
        { "people", 2, "Field Query users" },
        { "users(", 0, "Field Query users" },
        // Arguments, an input object's fields, enum values in an object and in a list.
        { "filter: {", 0, "Field Query users item filter" },
        { "role: ADMIN", 1, "Type UserFilter item role" },
        { "ADMIN", 2, "Type Role item ADMIN" },
        { "ids:", 1, "Type UserFilter item ids" },
        { "first: $first", 2, "Field Query users item first" },
        { "name\n", 2, "Field User name" },
        { "username", 3, "Field User username" },
        { "posts(", 0, "Field User posts" },
        { "first: 2", 0, "Field User posts item first" },
        { "title", 0, "Field Post title" },
        { "author", 0, "Field Post author" },
        { "role }", 0, "Field User role" },
        // An inline fragment's type and the fields in it.
        { "Post {", 0, "Type Post" },
        { "tags", 0, "Field Post tags" },
        // Meta-fields: the type each answers with.
        { "__typename", 3, "Type String" },
        { "__schema", 3, "Type __Schema" },
        { "queryType", 3, "Field __Schema queryType" },
        // A directive on a field, and its argument.
        { "@skip", 0, "Directive skip" },
        { "if: false", 0, "Directive skip item if" },
        // A fragment's type condition, and the fields in it.
        { "on User", 3, "Type User" },
        { "email", 0, "Field User email" },
        // A mutation's field, its input object's fields, and an enum value there.
        { "createUser", 4, "Field Mutation createUser" },
        { "input:", 0, "Field Mutation createUser item input" },
        { "name: \"a\"", 0, "Type CreateUserInput item name" },
        { "EDITOR", 0, "Type Role item EDITOR" },
        // Strings and punctuation document nothing.
        { "\"x\"", 1, null },
        { "{ id ...", 0, null },
    };

    [Theory]
    [MemberData(nameof(Carets))]
    public async Task The_name_under_the_caret_opens_the_pane_at_what_it_documents(string needle, int within, string? expected)
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var start = Query.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the query holds {needle}");
        Assert.Equal(expected, Describe(GraphQLDocs.At(Query, start + within, schema)));
    }

    private static string? Describe(GraphQLDocsLocation? location) => location switch
    {
        null => null,
        { Place: GraphQLDocsPlace.Field } => $"Field {location.Name} {location.Member}" + (location.Item is { } item ? $" item {item}" : ""),
        _ => $"{location.Place} {location.Name}" + (location.Item is { } item ? $" item {item}" : ""),
    };

    [Fact]
    public async Task A_half_typed_query_still_finds_what_the_caret_is_on()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();

        // Unclosed braces and a half-written argument, as while typing: the strict parser gives up here.
        Assert.NotNull(GraphQLParser.Parse("{ users(filter: { role: ").Error);
        Assert.Equal(GraphQLDocsLocation.Type("UserFilter", "role"), GraphQLDocs.At("{ users(filter: { role: ", 19, schema));
        Assert.Equal(GraphQLDocsLocation.Field("User", "posts"), GraphQLDocs.At("{ me { name posts", 15, schema));
        Assert.Null(GraphQLDocs.At("{ me { nope", 9, schema));
    }

    [Fact]
    public async Task The_schema_page_lists_the_roots_every_type_alphabetically_and_the_directives()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var rows = GraphQLDocs.Page(schema, GraphQLDocsLocation.Schema);
        var text = rows.Select(r => r.Text).ToList();

        Assert.Equal(
            [
                "Schema 14 types",
                "Root types", "query: Query", "mutation: Mutation",
                "All types (14)",
                "Boolean scalar", "CreateUserInput input", "Float scalar", "ID scalar", "Int scalar", "Mutation type", "Node interface",
                "Post type", "Query type", "Role enum", "SearchResult union", "String scalar", "User type", "UserFilter input",
                "Directives (3)",
            ],
            text.Take(20));
        // Introspection's own types are reached through links, not listed.
        Assert.DoesNotContain(text, t => t.StartsWith("__", StringComparison.Ordinal));
        Assert.Contains("@include(if: Boolean!)", text);
        Assert.Contains("@deprecated(reason: String! = \"No longer supported\")", text);
        // Each type row goes to its type's page.
        Assert.Equal(GraphQLDocsLocation.Type("User"), rows.Single(r => r.Text == "User type").Target);
    }

    [Fact]
    public async Task A_schema_with_subscriptions_lists_them_and_says_INU_doesnt_send_them()
    {
        var schema = GraphQLSchema.FromIntrospection(System.Text.Json.JsonDocument.Parse(LargeSchema.Introspection(40)).RootElement).Schema!;
        var text = GraphQLDocs.Page(schema, GraphQLDocsLocation.Schema).Select(r => r.Text).ToList();
        Assert.Contains("subscription: Subscription", text);
        Assert.Contains("Subscriptions are listed here, but INU doesn't send them.", text);
    }

    [Fact]
    public async Task An_object_types_page_has_its_kind_description_interfaces_and_fields_with_arguments_defaults_and_deprecations()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var rows = GraphQLDocs.Page(schema, GraphQLDocsLocation.Type("User"));

        Assert.Equal(
            [
                "type User",
                "A person who can sign in.",
                "Implements",
                "Node interface",
                "Fields (7)",
                "id: ID!",
                "name: String!",
                "email: String",
                "username: String",
                "Deprecated: Use name.",
                "role: Role!",
                "posts(first: Int = 10, after: String): [Post!]!",
                "friends: [User!]!",
            ],
            rows.Select(r => r.Text));

        var username = rows.Single(r => r.Text == "username: String");
        Assert.True(username.Spans[0].IsStruck);
        Assert.Equal(GraphQLDocsLocation.Field("User", "username"), username.Target);
        Assert.Equal(GraphQLDocsRowKind.Deprecation, rows.Single(r => r.Text.StartsWith("Deprecated", StringComparison.Ordinal)).Kind);

        // Every type named in a signature goes to its page.
        var posts = rows.Single(r => r.Text.StartsWith("posts(", StringComparison.Ordinal));
        Assert.Equal(
            [GraphQLDocsLocation.Field("User", "posts"), GraphQLDocsLocation.Type("Int"), GraphQLDocsLocation.Type("String"), GraphQLDocsLocation.Type("Post")],
            posts.Spans.Select(s => s.Target).OfType<GraphQLDocsLocation>());
    }

    [Fact]
    public async Task Interfaces_unions_enums_input_objects_and_scalars_each_show_what_they_have()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        string[] Page(string type) => [.. GraphQLDocs.Page(schema, GraphQLDocsLocation.Type(type)).Select(r => r.Text)];

        Assert.Equal(["interface Node", "Something with an id.", "Fields (1)", "id: ID!", "Implemented by", "Post type", "User type"], Page("Node"));
        Assert.Equal(["union SearchResult", "Possible types", "Post type", "User type"], Page("SearchResult"));
        Assert.Equal(["enum Role", "Values (4)", "ADMIN", "EDITOR", "VIEWER", "GUEST", "Deprecated: No longer used."], Page("Role"));
        Assert.Equal(["input CreateUserInput", "Input fields (3)", "name: String!", "email: String", "role: Role = VIEWER"], Page("CreateUserInput"));
        Assert.Equal("scalar String", Page("String")[0]);
        var guest = GraphQLDocs.Page(schema, GraphQLDocsLocation.Type("Role")).Single(r => r.Text == "GUEST");
        Assert.True(guest.Spans[0].IsStruck);
    }

    [Fact]
    public async Task A_fields_page_has_its_type_and_its_arguments_with_types_defaults_and_descriptions()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var rows = GraphQLDocs.Page(schema, GraphQLDocsLocation.Field("Query", "users"));

        Assert.Equal(["Query.users", "Type", "[User!]!", "Arguments (3)", "filter: UserFilter", "first: Int = 20", "active: Boolean"], rows.Select(r => r.Text));
        // The title's type goes back to the type's page, at this field.
        Assert.Equal(GraphQLDocsLocation.Type("Query", "users"), rows[0].Spans[0].Target);
        Assert.Equal(GraphQLDocsLocation.Type("User"), rows[2].Target);

        var me = GraphQLDocs.Page(schema, GraphQLDocsLocation.Field("Query", "me")).Select(r => r.Text).ToList();
        Assert.Equal(["Query.me", "The signed-in user.", "Type", "User", "Arguments (0)", "None."], me);
    }

    [Fact]
    public async Task A_directives_page_has_where_it_goes_and_its_arguments()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var rows = GraphQLDocs.Page(schema, GraphQLDocsLocation.Directive("include")).Select(r => r.Text).ToList();
        Assert.Equal("directive @include", rows[0]);
        Assert.Contains("FIELD, FRAGMENT_SPREAD, INLINE_FRAGMENT", rows);
        Assert.Equal("Arguments (1)", rows[^3]);
        Assert.Equal("if: Boolean!", rows[^2]);
    }

    [Fact]
    public async Task A_place_the_schema_no_longer_has_says_so_and_goes_back_to_the_schema()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var rows = GraphQLDocs.Page(schema, GraphQLDocsLocation.Field("User", "nickname"));
        Assert.Equal(["User.nickname", "The schema has no field “nickname” on “User” now. It may have been renamed or removed since it was last fetched.", "Schema"], rows.Select(r => r.Text));
        Assert.Equal(GraphQLDocsLocation.Schema, rows[^1].Target);
    }

    [Fact]
    public async Task A_location_with_an_item_picks_out_its_row()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var location = GraphQLDocsLocation.Type("Role", "VIEWER");
        var rows = GraphQLDocs.Page(schema, location);
        Assert.Equal("VIEWER", rows[GraphQLDocs.Focus(rows, location)].Text);

        var argument = GraphQLDocsLocation.Field("Query", "users", "first");
        rows = GraphQLDocs.Page(schema, argument);
        Assert.Equal("first: Int = 20", rows[GraphQLDocs.Focus(rows, argument)].Text);
        Assert.Equal(-1, GraphQLDocs.Focus(rows, argument.Page));
    }

    [Fact]
    public async Task Search_lists_matching_types_first_then_the_fields_values_and_input_fields_by_type()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();

        var result = GraphQLDocs.Search(schema, "user");
        Assert.Equal(
            [
                // Named exactly, then starting with it, then holding it.
                "User type", "  username",
                "UserFilter input",
                "CreateUserInput input",
                // Then the types with only a member that holds it, alphabetical.
                "Mutation type", "  createUser", "  deleteUser",
                "Query type", "  user", "  users",
            ],
            result.Rows.Select(r => new string(' ', r.Indent * 2) + r.Text));
        Assert.Equal(8, result.Matches);
        Assert.Equal(GraphQLDocsLocation.Field("Query", "users"), result.Rows[^1].Target);

        // Case doesn't matter, and an enum value is found in its type.
        var admin = GraphQLDocs.Search(schema, "admin");
        Assert.Equal(["Role enum", "ADMIN"], admin.Rows.Select(r => r.Text));
        Assert.Equal(GraphQLDocsLocation.Type("Role", "ADMIN"), admin.Rows[1].Target);
        Assert.Equal(1, admin.Matches);

        // A deprecated field is struck through here too.
        Assert.True(GraphQLDocs.Search(schema, "username").Rows.Single(r => r.Text == "username").Spans[0].IsStruck);
    }

    [Fact]
    public async Task Search_leaves_out_introspection_types_unless_asked_and_says_when_nothing_matches()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        Assert.DoesNotContain(GraphQLDocs.Search(schema, "type").Rows, r => r.Text.StartsWith("__", StringComparison.Ordinal));
        Assert.Contains(GraphQLDocs.Search(schema, "__ty").Rows, r => r.Text == "__Type type");

        var none = GraphQLDocs.Search(schema, "shiba");
        Assert.Equal(0, none.Matches);
        Assert.Equal(["Nothing in the schema is named with “shiba”."], none.Rows.Select(r => r.Text));
        Assert.Empty(GraphQLDocs.Search(schema, "  ").Rows);
    }

    [Fact]
    public void Search_over_a_thousand_types_stops_listing_at_its_limit_and_says_how_many_there_were()
    {
        var schema = GraphQLSchema.FromIntrospection(System.Text.Json.JsonDocument.Parse(LargeSchema.Introspection(1_000)).RootElement).Schema!;
        Assert.True(schema.Types.Count() >= 1_000);

        var result = GraphQLDocs.Search(schema, "e");
        Assert.True(result.Matches > GraphQLDocs.SearchRowLimit);
        Assert.Equal(GraphQLDocs.SearchRowLimit + 1, result.Rows.Count);
        Assert.Equal($"The first {GraphQLDocs.SearchRowLimit} rows of {result.Matches} matches are listed. Type more of the name to narrow them.", result.Rows[^1].Text);

        var page = GraphQLDocs.Page(schema, GraphQLDocsLocation.Schema);
        Assert.True(page.Count > 1_000);
    }
}
