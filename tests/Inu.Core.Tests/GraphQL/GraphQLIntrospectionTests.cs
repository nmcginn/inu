using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.GraphQL;
using Inu.Core.Http;
using Inu.Core.Tests.Http;
using Inu.Testing;

namespace Inu.Core.Tests.GraphQL;

/// <summary>
/// M12's schema: asked for with the request's own URL, headers, and auth (decision 137), from the
/// in-process Hot Chocolate fixture, read from its answer, and kept by endpoint and environment.
/// </summary>
public sealed class GraphQLIntrospectionTests : IAsyncLifetime
{
    private LoopbackServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await LoopbackServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static PreparedRequest Prepared(string url, params PreparedHeader[] headers) => new()
    {
        Name = "Me",
        Method = "POST",
        Url = url,
        Headers =
        [
            new("Host", new Uri(url).Authority, true, PreparedHeaderRole.Host),
            new("User-Agent", "inu/0.1.0", true, PreparedHeaderRole.Default),
            new("Accept", "*/*", true, PreparedHeaderRole.Default),
            .. headers,
            new("Content-Type", "application/json", true, PreparedHeaderRole.Default),
            new("Content-Length", "42", true, PreparedHeaderRole.ContentLength),
        ],
        Body = Encoding.UTF8.GetBytes("{\"query\":\"{ me { id } }\",\"variables\":{}}"),
        Options = new SendOptions { TimeoutMs = 10_000 },
        Source = "Orders API › graphql › me.yml",
    };

    private static Task<GraphQLIntrospectionResult> Fetch(PreparedRequest prepared) => FetchUntil(prepared, TestContext.Current.CancellationToken);

    private static async Task<GraphQLIntrospectionResult> FetchUntil(PreparedRequest prepared, CancellationToken cancellationToken)
    {
        var request = GraphQLIntrospection.Request(prepared);
        return await GraphQLIntrospection.FetchAsync(Send.Engine(), request, request.Options, cancellationToken);
    }

    [Fact]
    public async Task The_schema_is_read_from_hot_chocolates_answer_to_the_introspection_query()
    {
        var endpoint = new GraphQLFixtureServer(_server);
        var result = await Fetch(Prepared(endpoint.Url));
        Assert.Null(result.Error);
        var schema = result.Schema!;
        Assert.Equal(("Query", "Mutation", null), (schema.QueryType, schema.MutationType, schema.SubscriptionType));

        var user = schema.Type("User")!;
        Assert.Equal(GraphQLTypeKind.ObjectType, user.Kind);
        Assert.Equal("A person who can sign in.", user.Description);
        Assert.Equal(["Node"], user.Interfaces);
        var posts = user.Field("posts")!;
        Assert.Equal("[Post!]!", posts.Type.ToString());
        Assert.Equal(("first", "Int", "10"), (posts.Arguments[0].Name, posts.Arguments[0].Type.ToString(), posts.Arguments[0].DefaultValue));
        Assert.True(user.Field("username") is { IsDeprecated: true, DeprecationReason: "Use name." });

        Assert.Equal(["User", "Post"], schema.Type("SearchResult")!.PossibleTypes.Order(StringComparer.Ordinal).Reverse());
        Assert.Equal(["ADMIN", "EDITOR", "VIEWER", "GUEST"], schema.Type("Role")!.EnumValues.Select(v => v.Name));
        Assert.True(schema.Type("Role")!.EnumValues[^1].IsDeprecated);
        Assert.True(schema.Type("CreateUserInput")!.InputField("name")!.IsRequired);
        Assert.False(schema.Type("CreateUserInput")!.InputField("role")!.IsRequired);
        Assert.Contains(schema.Directives, d => d.Name == "include" && d.Locations.Contains("FIELD"));
    }

    [Fact]
    public async Task The_schema_request_is_a_post_of_the_query_with_every_header_the_request_sends()
    {
        var endpoint = new GraphQLFixtureServer(_server);
        await Fetch(Prepared(endpoint.Url, new PreparedHeader("X-Team", "Orders", true, PreparedHeaderRole.Written), new PreparedHeader("x-team", "dup", true, PreparedHeaderRole.Written), new PreparedHeader("X-Off", "no", false, PreparedHeaderRole.Written), new PreparedHeader("Authorization", "Bearer abc", true, PreparedHeaderRole.Auth)));

        var body = Encoding.UTF8.GetString(GraphQLIntrospection.Body.Span);
        var host = new Uri(endpoint.Url).Authority;
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: inu/0.1.0\r\nAccept: */*\r\nX-Team: Orders\r\nx-team: dup\r\nAuthorization: Bearer abc\r\nContent-Type: application/json\r\nContent-Length: {GraphQLIntrospection.Body.Length}\r\n\r\n{body}",
            Assert.Single(endpoint.Requests));
        using var json = JsonDocument.Parse(body);
        Assert.Equal(GraphQLIntrospection.Query, json.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    public void A_content_type_of_the_requests_own_is_replaced_in_its_place_and_one_is_added_when_none_is_sent()
    {
        var own = GraphQLIntrospection.Request(Prepared("http://h.test/graphql") with
        {
            Headers =
            [
                new("Content-Type", "application/graphql", true, PreparedHeaderRole.Written),
                new("X-A", "1", true, PreparedHeaderRole.Written),
                new("content-type", "text/plain", true, PreparedHeaderRole.Written),
                new("Content-Length", "3", true, PreparedHeaderRole.ContentLength),
            ],
        });
        Assert.Equal(["Content-Type: application/json", "X-A: 1", $"Content-Length: {GraphQLIntrospection.Body.Length}"], own.ToRequestSpec().Headers.Select(h => $"{h.Name}: {h.Value}"));

        var none = GraphQLIntrospection.Request(Prepared("http://h.test/graphql") with { Headers = [new("X-A", "1", true, PreparedHeaderRole.Written)] });
        Assert.Equal(["X-A: 1", "Content-Type: application/json"], none.ToRequestSpec().Headers.Select(h => $"{h.Name}: {h.Value}"));
        Assert.Equal("POST", none.Method);
        Assert.True(none.Options.DecodeContent);
    }

    [Fact]
    public async Task A_schema_request_turned_away_says_so_and_points_at_the_requests_auth()
    {
        var endpoint = new GraphQLFixtureServer(_server) { RequiredAuthorization = "Bearer right" };
        var result = await Fetch(Prepared(endpoint.Url, new PreparedHeader("Authorization", "Bearer wrong", true, PreparedHeaderRole.Auth)));
        Assert.Null(result.Schema);
        Assert.Equal(
            $"Fetching the schema from {endpoint.Url} failed: it answered 401 Unauthorized (with an error instead of a schema: \"The current user is not authorized to access this resource.\"). The schema is asked for with the request's own headers and auth: check them, or its environment.",
            result.Error);

        var allowed = await Fetch(Prepared(endpoint.Url, new PreparedHeader("Authorization", "Bearer right", true, PreparedHeaderRole.Auth)));
        Assert.NotNull(allowed.Schema);
    }

    [Fact]
    public async Task An_api_key_or_token_in_the_query_is_sent_but_never_shown_in_what_the_tab_says()
    {
        var endpoint = new GraphQLFixtureServer(_server) { RequiredAuthorization = "Bearer right" };
        var prepared = Prepared(endpoint.Url + "?team=orders&api_key=s3cr3t-key") with { SecretQueryParameters = ["api_key"] };

        var result = await Fetch(prepared);

        Assert.StartsWith($"POST {endpoint.Path}?team=orders&api_key=s3cr3t-key HTTP/1.1\r\n", endpoint.Requests.Single(), StringComparison.Ordinal);
        Assert.StartsWith($"Fetching the schema from {endpoint.Url}?team=orders&api_key=<redacted> failed: it answered 401 Unauthorized", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", result.Error, StringComparison.Ordinal);
        Assert.Equal($"{endpoint.Url}?team=orders&api_key=<redacted>", GraphQLIntrospection.ShownUrl(prepared));
    }

    [Fact]
    public async Task Introspection_turned_off_is_said_in_the_servers_words()
    {
        var endpoint = new GraphQLFixtureServer(_server) { IntrospectionOff = true };
        var result = await Fetch(Prepared(endpoint.Url));
        Assert.Equal(
            $"Fetching the schema from {endpoint.Url} failed: it answered with an error instead of a schema: \"Introspection is not allowed for the current request.\". The server may have introspection turned off, or want other headers or auth.",
            result.Error);
    }

    [Fact]
    public async Task A_web_page_or_a_missing_endpoint_says_to_check_the_url()
    {
        var page = new GraphQLFixtureServer(_server) { AnswersWithPage = true };
        Assert.Equal(
            $"Fetching the schema from {page.Url} failed: it answered 200 OK with a body that isn't JSON. It's a web page: check that the URL is the GraphQL endpoint.",
            (await Fetch(Prepared(page.Url))).Error);

        var missing = _server.Url("/nothing-here");
        Assert.Equal(
            $"Fetching the schema from {missing} failed: it answered 404 Not Found. Check that the URL is the GraphQL endpoint.",
            (await Fetch(Prepared(missing))).Error);
    }

    [Fact]
    public async Task Json_that_isnt_a_schema_and_an_empty_body_are_said()
    {
        _server.RouteBytes("/gql/empty-object", "{\"data\":{}}"u8.ToArray(), ("Content-Type", "application/json"));
        _server.RouteBytes("/gql/no-types", "{\"data\":{\"__schema\":{\"queryType\":{\"name\":\"Query\"},\"types\":[]}}}"u8.ToArray(), ("Content-Type", "application/json"));
        _server.RouteBytes("/gql/empty", [], ("Content-Type", "application/json"));
        Assert.EndsWith("failed: the answer has no data.__schema.", (await Fetch(Prepared(_server.Url("/gql/empty-object")))).Error, StringComparison.Ordinal);
        Assert.EndsWith("failed: the answer's schema has no types.", (await Fetch(Prepared(_server.Url("/gql/no-types")))).Error, StringComparison.Ordinal);
        Assert.EndsWith("failed: it answered 200 OK with a body that isn't JSON.", (await Fetch(Prepared(_server.Url("/gql/empty")))).Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gzipped_answer_is_read_whatever_the_request_said_about_decoding()
    {
        var answer = Encoding.UTF8.GetBytes(await GraphQLFixtureServer.ExecuteAsync(GraphQLIntrospection.Query));
        using var compressed = new MemoryStream();
        await using (var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            await gzip.WriteAsync(answer, TestContext.Current.CancellationToken);
        }

        _server.RouteBytes("/gql/gzip", compressed.ToArray(), ("Content-Type", "application/json"), ("Content-Encoding", "gzip"));
        var prepared = Prepared(_server.Url("/gql/gzip"), new PreparedHeader("Accept-Encoding", "gzip", true, PreparedHeaderRole.Written));
        var result = await Fetch(prepared with { Options = prepared.Options with { DecodeContent = false } });
        Assert.Null(result.Error);
        Assert.NotNull(result.Schema!.Type("User"));
    }

    [Fact]
    public async Task A_server_that_never_answers_times_out_and_cancelling_is_a_value_not_an_error()
    {
        var prepared = Prepared(_server.Url("/never"));
        var timedOut = await Fetch(prepared with { Options = prepared.Options with { TimeoutMs = 200 } });
        Assert.StartsWith($"Fetching the schema from {_server.Url("/never")} failed: ", timedOut.Error, StringComparison.Ordinal);
        Assert.Contains("200 ms", timedOut.Error, StringComparison.Ordinal);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(100));
        var started = System.Diagnostics.Stopwatch.StartNew();
        var cancelled = await FetchUntil(prepared with { Options = prepared.Options with { TimeoutMs = null } }, cancel.Token);
        Assert.True(cancelled.Cancelled);
        Assert.Null(cancelled.Error);
        Timings.Check(CiBudgets.Cancel, started.Elapsed - TimeSpan.FromMilliseconds(100));
    }

    [Fact]
    public async Task A_connection_refused_says_so()
    {
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var result = await Fetch(Prepared($"http://127.0.0.1:{port}/graphql"));
        Assert.StartsWith($"Fetching the schema from http://127.0.0.1:{port}/graphql failed: ", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Schemas_are_kept_by_endpoint_and_environment_and_fetching_again_replaces_one()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var cache = new GraphQLSchemaCache();
        var local = GraphQLSchemaKey.For("http://localhost:8080/graphql", "/collections/orders", "local");
        var staging = GraphQLSchemaKey.For("http://localhost:8080/graphql", "/collections/orders", "staging");
        var none = GraphQLSchemaKey.For("http://localhost:8080/graphql", "/collections/orders", null);
        var otherEndpoint = GraphQLSchemaKey.For("http://localhost:8080/v2/graphql", "/collections/orders", "local");
        var otherCollection = GraphQLSchemaKey.For("http://localhost:8080/graphql", "/collections/billing", "local");
        var first = new GraphQLCachedSchema(schema, "http://localhost:8080/graphql", DateTimeOffset.UnixEpoch);
        cache.Set(local, first);

        Assert.Same(first, cache.Get(GraphQLSchemaKey.For("http://localhost:8080/graphql", "/collections/orders", "local")));
        Assert.Null(cache.Get(staging));
        Assert.Null(cache.Get(none));
        Assert.Null(cache.Get(otherEndpoint));
        Assert.Null(cache.Get(otherCollection));

        var second = first with { FetchedAt = DateTimeOffset.UnixEpoch.AddHours(1) };
        cache.Set(local, second);
        Assert.Same(second, cache.Get(local));
        Assert.Null(await cache.ForgetAsync(local, TestContext.Current.CancellationToken));
        Assert.Null(cache.Get(local));
        Assert.False(cache.KeepsSchemas);
    }

    [Fact]
    public async Task The_schema_is_described_by_where_and_when_it_came_from_and_its_types()
    {
        var schema = await GraphQLFixtureServer.SchemaAsync();
        var zone = TimeZoneInfo.CreateCustomTimeZone("plus-nine", TimeSpan.FromHours(9), "plus-nine", "plus-nine");
        var types = schema.Types.Count(t => !t.Name.StartsWith("__", StringComparison.Ordinal));
        var fetched = new DateTimeOffset(2026, 12, 14, 10, 4, 5, TimeSpan.Zero);
        var cached = new GraphQLCachedSchema(schema, "http://localhost:8080/graphql", fetched);
        Assert.Equal(
            $"Schema from http://localhost:8080/graphql, fetched 2 days ago (2026-12-14 19:04:05): {types} types.",
            GraphQLIntrospection.Describe(cached, fetched.AddDays(2).AddHours(23), zone));
        Assert.StartsWith("Schema from http://localhost:8080/graphql, fetched just now (2026-12-14 19:04:05)", GraphQLIntrospection.Describe(cached, fetched.AddSeconds(59), zone), StringComparison.Ordinal);
        Assert.StartsWith("No schema yet: Fetch schema asks the endpoint for one", GraphQLIntrospection.Describe(null, fetched, zone), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(59, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(59 * 60 + 59, "59 minutes ago")]
    [InlineData(60 * 60, "1 hour ago")]
    [InlineData(23 * 3600 + 3599, "23 hours ago")]
    [InlineData(24 * 3600, "1 day ago")]
    [InlineData(400 * 24 * 3600, "400 days ago")]
    [InlineData(-3600, "just now")]
    public void How_long_ago_is_said_in_the_largest_whole_unit(int seconds, string expected) =>
        Assert.Equal(expected, GraphQLIntrospection.Ago(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public async Task Cancelled_while_the_answer_is_packed_the_fetch_is_cancelled_and_nothing_is_kept()
    {
        var endpoint = new GraphQLFixtureServer(_server);
        var request = GraphQLIntrospection.Request(Prepared(endpoint.Url));
        using var sent = await Send.Engine().SendAsync(request.ToRequestSpec(), request.Options, TestContext.Current.CancellationToken);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var read = GraphQLIntrospection.Read(sent, endpoint.Url, cancelled.Token);

        Assert.True(read.Cancelled);
        Assert.Null(read.Schema);
        Assert.Null(read.Error);
        Assert.True(read.PackedAnswer.IsEmpty);
        Assert.Throws<OperationCanceledException>(() => GraphQLSchemaStore.Pack(new MemoryStream(new byte[200_000]), cancelled.Token));
        Assert.NotNull(GraphQLIntrospection.Read(sent, endpoint.Url, TestContext.Current.CancellationToken).Schema);
    }

    [Fact]
    public async Task A_fetched_schema_comes_with_the_servers_answer_packed_as_the_store_keeps_it()
    {
        var endpoint = new GraphQLFixtureServer(_server);
        var result = await Fetch(Prepared(endpoint.Url));
        Assert.NotNull(result.Schema);
        var unpacked = GraphQLSchemaStore.Unpack(result.PackedAnswer.ToArray());
        Assert.Null(unpacked.Error);
        Assert.Equal(result.Schema.Types.Select(t => t.Name), unpacked.Schema!.Types.Select(t => t.Name));

        // A failure carries nothing to keep.
        endpoint.RequiredAuthorization = "Bearer someone-else";
        Assert.True((await Fetch(Prepared(endpoint.Url))).PackedAnswer.IsEmpty);
    }

    [Fact]
    public void An_introspection_answer_that_isnt_an_object_or_has_odd_parts_is_read_as_far_as_it_goes()
    {
        using var array = JsonDocument.Parse("[]");
        Assert.Equal("the answer isn't a JSON object", GraphQLSchema.FromIntrospection(array.RootElement).Error);

        // A type of a kind INU doesn't know, a field with no type, and a type ref with no name are passed over.
        using var odd = JsonDocument.Parse("""
            {"data":{"__schema":{"queryType":{"name":"Q"},"types":[
              {"kind":"OBJECT","name":"Q","fields":[{"name":"a","type":{"kind":"SCALAR","name":"String"}},{"name":"b"},{"name":"c","type":{"kind":"NON_NULL"}}]},
              {"kind":"MYSTERY","name":"M"},
              {"kind":"SCALAR","name":"String"}
            ]}}}
            """);
        var schema = GraphQLSchema.FromIntrospection(odd.RootElement).Schema!;
        Assert.Equal(["a"], schema.Type("Q")!.Fields.Select(f => f.Name));
        Assert.Null(schema.Type("M"));
        Assert.Empty(schema.Directives);
    }
}
