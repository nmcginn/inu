using System.Globalization;
using System.Text;
using Inu.Core.Collections;
using Inu.Core.GraphQL;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M30's Core: the one GraphQL body builder both kinds of tab send with, the reader that tells a
/// GraphQL body from any other JSON when a tab switches to GraphQL, a plain tab's schema request,
/// and a GraphQL tab's send saved into a collection as a GraphQL request.
/// </summary>
public sealed class GraphQLRequestBodyTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static GraphQLBodyParts? Read(string body) => GraphQLRequestBody.Read(Encoding.UTF8.GetBytes(body));

    [Theory]
    [InlineData("{ me }", "", "{\"query\":\"{ me }\",\"variables\":{}}")]
    [InlineData("{ me }", "  \n", "{\"query\":\"{ me }\",\"variables\":{}}")]
    [InlineData("", "", "{\"query\":\"\",\"variables\":{}}")]
    [InlineData("query Q($n: Int) {\n  a(n: $n)\n}", "{\n  // a comment\n  \"n\": 2\n}", "{\"query\":\"query Q($n: Int) {\\n  a(n: $n)\\n}\",\"variables\":{\"n\":2}}")]
    [InlineData("{ s(t: \"犬 🐕\") }", "{ \"名\": \"柴\" }", "{\"query\":\"{ s(t: \\\"犬 🐕\\\") }\",\"variables\":{\"名\":\"柴\"}}")]
    public void The_body_is_what_Bruno_sends_JSON_stringify_of_the_query_and_the_parsed_variables(string query, string variables, string expected)
    {
        Assert.Equal(expected, Encoding.UTF8.GetString(GraphQLRequestBody.Build(query, variables)!));
    }

    [Theory]
    [InlineData("{ n: 1 }")]
    [InlineData("{")]
    [InlineData("not json")]
    public void Variables_that_aren_t_JSON_build_no_body(string variables)
    {
        Assert.Null(GraphQLRequestBody.Build("{ me }", variables));
    }

    [Theory]
    [InlineData("{\"query\":\"{ me }\"}", "{ me }", null, null)]
    [InlineData("  \r\n{\"query\":\"{ me }\",\"variables\":null,\"operationName\":null}", "{ me }", null, null)]
    [InlineData("{\"variables\": {\"a\": [1, 2]}, \"query\": \"q\"}", "q", "{\"a\": [1, 2]}", null)]
    [InlineData("{\"query\":\"query A { a }\",\"operationName\":\"A\"}", "query A { a }", null, "A")]
    [InlineData("{\"query\":\"\\u72ac\"}", "犬", null, null)]
    public void A_GraphQL_body_is_read_into_its_query_variables_and_operation(string body, string query, string? variables, string? operation)
    {
        Assert.Equal(new GraphQLBodyParts(query, variables, operation), Read(body));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"name\":\"shiba\"}")]
    [InlineData("{\"query\":1}")]
    [InlineData("{\"query\":\"q\",\"variables\":[]}")]
    [InlineData("{\"query\":\"q\",\"variables\":\"{}\"}")]
    [InlineData("{\"query\":\"q\",\"operationName\":1}")]
    [InlineData("{\"query\":\"q\",\"extensions\":{}}")]
    [InlineData("{\"query\":\"a\",\"query\":\"b\"}")]
    [InlineData("{\"query\":\"q\"} trailing")]
    [InlineData("{\"query\":\"q\"")]
    [InlineData("\uFEFF{\"query\":\"q\"}")]
    [InlineData("query { me }")]
    public void Anything_else_is_not_taken_for_GraphQL(string body)
    {
        Assert.Null(Read(body));
    }

    [Fact]
    public void Bytes_that_aren_t_UTF_8_are_not_taken_for_GraphQL()
    {
        Assert.Null(GraphQLRequestBody.Read(new byte[] { (byte)'{', (byte)'"', 0xFF, 0xFE, (byte)'"', (byte)':', (byte)'1', (byte)'}' }));
    }

    [Fact]
    public void A_built_body_reads_back_to_what_built_it()
    {
        var built = GraphQLRequestBody.Build("query 犬 { a }", "{\"x\": [1, {\"y\": null}]}")!;
        var parts = GraphQLRequestBody.Read(built)!;
        Assert.Equal("query 犬 { a }", parts.Query);
        Assert.Equal(built, GraphQLRequestBody.Build(parts.Query, parts.Variables!));
    }

    [Fact]
    public void A_plain_tab_s_schema_request_keeps_its_headers_as_typed_and_follows_the_body()
    {
        var length = GraphQLIntrospection.Body.Length.ToString(CultureInfo.InvariantCulture);
        var request = new RequestSpec("GET", "http://api.test/graphql", [
            new("Host", "api.test"),
            new("authorization", "Bearer t") { Separator = ":" },
            new("X-Dup", "1"),
            new("X-Dup", "2"),
            new("Content-Length", "41"),
            new("content-type", "text/plain"),
            new("Content-Type", "application/xml"),
        ], "{\"query\":\"{ me }\"}"u8.ToArray());

        var asking = GraphQLIntrospection.Request(request);

        Assert.Equal("POST", asking.Method);
        Assert.Equal(request.Url, asking.Url);
        Assert.Equal(GraphQLIntrospection.Body.ToArray(), asking.Body.ToArray());
        Assert.Equal(
            [new("Host", "api.test"), new("authorization", "Bearer t") { Separator = ":" }, new("X-Dup", "1"), new("X-Dup", "2"), new("Content-Length", length), new("content-type", "application/json")],
            asking.Headers);

        // With neither, Content-Length then Content-Type, as a collection's GraphQL request sends them.
        var bare = GraphQLIntrospection.Request(new RequestSpec("POST", "http://api.test/graphql", [new("Host", "api.test")]));
        Assert.Equal([new("Host", "api.test"), new("Content-Length", length), new("Content-Type", "application/json")], bare.Headers);
    }

    private static async Task<(string Root, CollectionSaveResult Saved)> SaveAsync(string format, byte[] body, GraphQLBodyParts? graphQL, params HttpHeader[] extra)
    {
        var root = NewDirectory();
        Directory.CreateDirectory(Path.Join(root, "api"));
        if (format == "yml")
        {
            await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n", Token);
        }
        else
        {
            await File.WriteAllTextAsync(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Saved\",\n  \"type\": \"collection\"\n}\n", Token);
        }

        HttpHeader[] headers =
        [
            new("Host", "api.test"), new("User-Agent", RequestDefaults.UserAgent), new("Accept", "*/*"), .. extra,
            new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)), new("Content-Type", "application/json"),
        ];
        var store = Store(NewDirectory());
        var id = await store.SaveAsync(Record("http://api.test/graphql", "POST", requestBody: body, headers: headers));
        var entry = await store.GetAsync(id);
        return (root, await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Users", Disk, graphQL, Token));
    }

    private static async Task<(CollectionRequest Request, PreparedRequest Prepared)> ReadBackAsync(string root, string file)
    {
        var collection = (await CollectionFormats.OpenAsync(root, Disk, Token)).Collection!;
        var request = collection.Root.Items.OfType<CollectionFolder>().Single().Items.OfType<CollectionRequest>().Single(r => r.Path == file);
        return (request, (await CollectionRequestPreparer.PrepareAsync(collection, request, Disk, Token)).Request!);
    }

    [Theory]
    [InlineData("yml")]
    [InlineData("bru")]
    public async Task A_GraphQL_tab_s_send_is_saved_as_a_GraphQL_request_with_the_tab_s_query_and_variables_and_sends_the_same(string format)
    {
        const string Query = "query Users($first: Int) {\n  users(first: $first) { id }\n}";
        const string Variables = "{\n  \"first\": 2\n}";
        var body = GraphQLRequestBody.Build(Query, Variables)!;

        var (root, saved) = await SaveAsync(format, body, new GraphQLBodyParts(Query, Variables, null), new HttpHeader("X-Team", "shop"));

        Assert.True(saved.Saved, saved.Error);
        Assert.Empty(saved.Notes);
        var (request, prepared) = await ReadBackAsync(root, saved.FilePath!);
        Assert.Equal(CollectionRequestKind.GraphQL, request.Kind);
        Assert.Equal(Query, request.Body.GraphQLQuery);
        Assert.Equal(Variables, request.Body.GraphQLVariables);
        Assert.Equal([new CollectionHeader("X-Team", "shop", true)], request.Headers);
        Assert.Equal(body, prepared.Body.ToArray());
    }

    [Fact]
    public async Task A_tab_edited_since_its_send_saves_the_query_the_body_holds()
    {
        var body = GraphQLRequestBody.Build("{ me { id } }", "{\"a\": 1}")!;

        var (root, saved) = await SaveAsync("yml", body, new GraphQLBodyParts("{ me { id name } }", "", null));

        Assert.True(saved.Saved, saved.Error);
        Assert.Empty(saved.Notes);
        var (request, prepared) = await ReadBackAsync(root, saved.FilePath!);
        Assert.Equal(CollectionRequestKind.GraphQL, request.Kind);
        Assert.Equal("{ me { id } }", request.Body.GraphQLQuery);
        Assert.Equal("{\"a\":1}", request.Body.GraphQLVariables);
        Assert.Equal(body, prepared.Body.ToArray());
    }

    [Fact]
    public async Task A_body_no_query_builds_is_saved_as_HTTP_with_the_body_sent()
    {
        var body = "{\"query\":\"{ me }\",\"operationName\":null}"u8.ToArray();

        var (root, saved) = await SaveAsync("yml", body, new GraphQLBodyParts("{ me }", "", null));

        Assert.True(saved.Saved, saved.Error);
        var (request, prepared) = await ReadBackAsync(root, saved.FilePath!);
        Assert.Equal(CollectionRequestKind.Http, request.Kind);
        Assert.Equal(CollectionBodyKind.Json, request.Body.Kind);
        Assert.Equal(body, prepared.Body.ToArray());
    }

    [Fact]
    public async Task Without_the_hint_a_GraphQL_looking_body_is_still_saved_as_HTTP_as_before()
    {
        var body = GraphQLRequestBody.Build("{ me }", "")!;

        var (root, saved) = await SaveAsync("yml", body, graphQL: null);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(CollectionRequestKind.Http, (await ReadBackAsync(root, saved.FilePath!)).Request.Kind);
    }
}
