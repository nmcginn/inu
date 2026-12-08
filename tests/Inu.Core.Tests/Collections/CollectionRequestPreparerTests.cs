using System.Globalization;
using System.Text;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Core.Tests.Http;
using static Inu.Core.Tests.Collections.OpenCollectionTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// A collection request becomes exactly the request INU sends (decision 83): every header a row,
/// Bruno's inherited headers and body Content-Types made visible, the bodies Bruno would send, and
/// a note for each thing Bruno would do that INU doesn't.
/// </summary>
public sealed class CollectionRequestPreparerTests(ServerFixture fixture)
{
    private static CollectionRequest Find(CollectionTree collection, string fileName)
    {
        static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
            folder.Items.SelectMany(i => i is CollectionFolder child ? All(child) : [i]);
        return All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetFileName(r.Path) == fileName);
    }

    private static async Task<PreparedRequest> PrepareAsync(string fixtureName, string fileName)
    {
        var collection = await OpenFixtureAsync(fixtureName);
        var result = await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, fileName), new PhysicalFileSystem(), Token);
        Assert.Null(result.Error);
        return result.Request!;
    }

    /// <summary>A collection written to a fresh directory: relative path and text for each file.</summary>
    private static async Task<CollectionTree> CollectionAsync(params (string Path, string Text)[] files)
    {
        var directory = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        var result = await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token);
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(result.Collection!.BrokenFiles);
        return result.Collection!;
    }

    private static string Request(string url, string extra = "", string method = "POST") =>
        $"info:\n  name: r\n  type: http\n\nhttp:\n  method: {method}\n  url: \"{url}\"\n{extra}";

    [Fact]
    public async Task Collection_and_folder_headers_come_first_and_one_set_lower_down_replaces_the_same_name_in_its_place()
    {
        var prepared = await PrepareAsync("orders-api", "create-user.yml");

        Assert.Equal(
            [
                new PreparedHeader("Host", "", true, PreparedHeaderRole.Host),
                new PreparedHeader("User-Agent", RequestDefaults.UserAgent, true, PreparedHeaderRole.Default),
                new PreparedHeader("Accept", "*/*", true, PreparedHeaderRole.Default),
                new PreparedHeader("X-Client", "users-folder", true, PreparedHeaderRole.Written),
                new PreparedHeader("X-Debug", "1", false, PreparedHeaderRole.Written),
                new PreparedHeader("X-Team", "payments", true, PreparedHeaderRole.Written),
                new PreparedHeader("Content-Type", "application/json", true, PreparedHeaderRole.Written),
                new PreparedHeader("X-Request-Id", "abc-123", true, PreparedHeaderRole.Written),
                new PreparedHeader("x-dup", "1", true, PreparedHeaderRole.Written),
                new PreparedHeader("x-dup", "2", true, PreparedHeaderRole.Written),
                new PreparedHeader("X-Trace", "on", false, PreparedHeaderRole.Written),
                new PreparedHeader("Content-Length", "47", true, PreparedHeaderRole.ContentLength),
            ],
            prepared.Headers);
        Assert.Equal("Orders API › Users › create-user.yml", prepared.Source);
    }

    [Fact]
    public async Task The_request_reaches_the_server_exactly_as_its_rows_show_duplicates_case_and_body_included()
    {
        var url = fixture.Server.Url("/echo");
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\nrequest:\n  headers:\n    - name: x-from-collection\n      value: c\n    - name: X-Over\n      value: collection\n"),
            ("api/folder.yml", "info:\n  name: API\n  type: folder\nrequest:\n  headers:\n    - name: X-FOLDER\n      value: f\n"),
            ("api/echo.yml", Request(url, "  headers:\n    - name: x-over\n      value: request\n    - name: X-Dup\n      value: \"1\"\n    - name: x-dup\n      value: \"2\"\n    - name: Off\n      value: x\n      disabled: true\n  body:\n    type: json\n    data: |-\n      {\"name\": \"柴犬\"}\n", method: "GET")));

        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "echo.yml"), new PhysicalFileSystem(), Token)).Request!;
        var result = await Send.Async(prepared.ToRequestSpec(), prepared.Options);

        var body = "{\"name\": \"柴犬\"}";
        var host = $"127.0.0.1:{fixture.Server.HttpPort}";
        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nx-from-collection: c\r\nx-over: request\r\nX-FOLDER: f\r\nX-Dup: 1\r\nx-dup: 2\r\n"
                + $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nContent-Type: application/json\r\n\r\n{body}",
            result.BodyText());
    }

    [Theory]
    [InlineData("json", "{\"a\":1}", "application/json")]
    [InlineData("json", "", null)]
    [InlineData("text", "hello", "text/plain")]
    [InlineData("xml", "<a/>", "application/xml")]
    [InlineData("sparql", "SELECT * WHERE {}", "application/sparql-query")]
    public async Task Each_body_type_gets_Brunos_Content_Type_as_a_visible_row_unless_one_is_written(string type, string data, string? contentType)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("default.yml", Request("http://api.test/x", $"  body:\n    type: {type}\n    data: '{data}'\n")),
            ("written.yml", Request("http://api.test/x", $"  headers:\n    - name: content-type\n      value: text/x-mine\n  body:\n    type: {type}\n    data: '{data}'\n")));

        var defaulted = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "default.yml"), new PhysicalFileSystem(), Token)).Request!;
        var written = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "written.yml"), new PhysicalFileSystem(), Token)).Request!;

        Assert.Equal(data, Encoding.UTF8.GetString(defaulted.Body.Span));
        Assert.Equal(contentType, defaulted.Headers.SingleOrDefault(h => h.Name == "Content-Type")?.Value);
        if (contentType is not null)
        {
            Assert.Equal(PreparedHeaderRole.Default, defaulted.Headers.Single(h => h.Name == "Content-Type").Role);
            Assert.Contains("Content-Type", defaulted.Options.DefaultHeaderNames);
        }

        Assert.Equal(["text/x-mine"], written.Headers.Where(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value));
    }

    [Fact]
    public async Task A_form_body_is_encoded_as_URLSearchParams_encodes_it_with_disabled_fields_left_out()
    {
        var prepared = await PrepareAsync("orders-api", "login.yml");

        Assert.Equal("user+name=ada+lovelace&password=p%40ss%26word%3D*.-_%7E%21&city=Z%C3%BCrich+%F0%9F%90%95", Encoding.UTF8.GetString(prepared.Body.Span));
        Assert.Equal("application/x-www-form-urlencoded", prepared.Headers.Single(h => h.Name == "Content-Type").Value);
    }

    [Fact]
    public async Task A_GraphQL_request_sends_the_JSON_Bruno_sends_with_comments_taken_out_of_its_variables()
    {
        var prepared = await PrepareAsync("orders-api", "me.yml");

        Assert.Equal("POST", prepared.Method);
        Assert.Equal(
            "{\"query\":\"query Me($first: Int) {\\n  me { id name orders(first: $first) { id } }\\n}\",\"variables\":{\"first\":10,\"note\":\"ünïcode \\\"quoted\\\" <tag>\",\"ratio\":1.5}}",
            Encoding.UTF8.GetString(prepared.Body.Span));
        Assert.Equal("application/json", prepared.Headers.Single(h => h.Name == "Content-Type").Value);
    }

    [Fact]
    public async Task GraphQL_variables_that_are_not_JSON_leave_nothing_to_send_and_say_so()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("q.yml", "info:\n  name: q\n  type: graphql\ngraphql:\n  url: http://api.test/graphql\n  body:\n    query: '{ me }'\n    variables: '{ first: 1 }'\n"));

        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "q.yml"), new PhysicalFileSystem(), Token)).Request!;

        Assert.True(prepared.Body.IsEmpty);
        Assert.Contains("GraphQL variables aren't valid JSON", prepared.BodyProblem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Path_parameters_fill_their_segments_and_the_requests_own_settings_become_its_send_options()
    {
        var prepared = await PrepareAsync("orders-api", "get-user.yml");

        // :orderId has no value, so it stays as written, as in Bruno.
        Assert.Equal("http://localhost:8080/users/42/orders/:orderId", prepared.Url);
        Assert.False(prepared.Options.FollowRedirects);
        Assert.Equal(2500, prepared.Options.TimeoutMs);
        Assert.Equal(5, prepared.Options.MaxRedirects);
        Assert.Equal("localhost:8080", prepared.Headers[0].Value);

        var health = await PrepareAsync("orders-api", "health.yml");
        Assert.True(health.Options.FollowRedirects);
        Assert.Null(health.Options.TimeoutMs);
        Assert.Empty(health.Notes);
    }

    [Theory]
    [InlineData("http://h/users/:id", "http://h/users/7")]
    [InlineData("http://h/users/:id/", "http://h/users/7/")]
    [InlineData("http://h/users/:id?x=:id#:id", "http://h/users/7?x=:id#:id")]
    [InlineData("http://h/Users(:id)", "http://h/Users(7)")]
    [InlineData("http://h/Users(Key=':id')", "http://h/Users(Key='7')")]
    [InlineData("http://h/users/:idx", "http://h/users/:idx")]
    [InlineData("http://h:8080", "http://h:8080")]
    public void Path_parameters_replace_only_whole_segments_and_OData_keys(string url, string expected) =>
        Assert.Equal(expected, CollectionRequestPreparer.FillPathParams(url, [new CollectionParam("id", "7", CollectionParamKind.Path, true), new CollectionParam("q", "x", CollectionParamKind.Query, true)]));

    [Fact]
    public async Task A_file_body_is_the_selected_file_read_from_the_collection_with_its_content_type()
    {
        var prepared = await PrepareAsync("orders-api", "upload-raw.yml");

        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "orders-api", "forms", "data", "avatar.bin"), Token), prepared.Body.ToArray());
        Assert.Equal("image/png", prepared.Headers.Single(h => h.Name == "Content-Type").Value);
        Assert.Equal(prepared.Body.Length.ToString(CultureInfo.InvariantCulture), prepared.Headers.Single(h => h.Name == "Content-Length").Value);
    }

    [Fact]
    public async Task A_missing_body_file_or_a_multipart_form_is_a_body_problem_never_an_empty_send()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("missing.yml", Request("http://api.test/x", "  body:\n    type: file\n    data:\n      - filePath: nowhere.bin\n        contentType: ''\n        selected: true\n")));

        var missing = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "missing.yml"), new PhysicalFileSystem(), Token)).Request!;
        var multipart = await PrepareAsync("orders-api", "upload-avatar.yml");

        Assert.Contains("nowhere.bin, which isn't there", missing.BodyProblem, StringComparison.Ordinal);
        Assert.Contains("multipart form", multipart.BodyProblem, StringComparison.Ordinal);
        Assert.DoesNotContain(multipart.Headers, h => h.Name == "Content-Type");
    }

    [Fact]
    public async Task Auth_variables_scripts_and_assertions_INU_does_not_apply_are_each_named_in_a_note()
    {
        var create = await PrepareAsync("orders-api", "create-user.yml");
        var delete = await PrepareAsync("orders-api", "delete-user.yml");

        Assert.Equal(
            [
                "{{baseUrl}} is sent as written: INU doesn't fill in collection variables or environments yet.",
                "Bruno would add its Bearer token auth, set on the folder 'Users'. INU doesn't apply collection auth yet, so it's sent without it; add an Authorization header to send it.",
                "Its scripts, tests, and assertions don't run: INU doesn't run Bruno's scripts.",
            ],
            create.Notes);
        Assert.Contains(delete.Notes, n => n.StartsWith("Bruno would add its Basic auth.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("apikey", "Bruno would add its API key auth. INU doesn't apply collection auth yet, so it's sent without it; add the key as a header or query parameter to send it.")]
    [InlineData("awsv4", "Bruno would add its AWS Signature v4 auth. INU doesn't apply collection auth yet, so it's sent without it.")]
    [InlineData("custom-mode", "Bruno would add its custom-mode auth. INU doesn't apply collection auth yet, so it's sent without it.")]
    public async Task The_auth_note_says_what_can_be_done_instead_only_where_something_can(string mode, string note)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("a.yml", Request("http://api.test/x", $"  auth:\n    type: {mode}\n", method: "GET")));

        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "a.yml"), new PhysicalFileSystem(), Token)).Request!;

        Assert.Equal([note], prepared.Notes);
    }

    [Fact]
    public async Task A_JSON_body_with_comments_is_sent_as_shown_and_the_note_says_Bruno_would_take_them_out()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("c.yml", Request("http://api.test/x", "  body:\n    type: json\n    data: |-\n      {\n        // why\n        \"a\": 1\n      }\n")));

        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "c.yml"), new PhysicalFileSystem(), Token)).Request!;

        Assert.Contains("// why", Encoding.UTF8.GetString(prepared.Body.Span), StringComparison.Ordinal);
        Assert.Contains(prepared.Notes, n => n.Contains("comments", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ticker.yml", "a WebSocket request")]
    [InlineData("orders-stream.yml", "a gRPC request")]
    public async Task WebSocket_and_gRPC_requests_say_INU_does_not_send_them(string fileName, string what)
    {
        var collection = await OpenFixtureAsync("orders-api");

        var result = await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, fileName), new PhysicalFileSystem(), Token);

        Assert.Null(result.Request);
        Assert.Contains(what, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_header_with_curls_default_name_replaces_the_default()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("ua.yml", Request("http://api.test/x", "  headers:\n    - name: user-agent\n      value: mine\n    - name: Accept\n      value: off\n      disabled: true\n", method: "GET")));

        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, "ua.yml"), new PhysicalFileSystem(), Token)).Request!;

        Assert.Equal(["Host", "Accept", "user-agent", "Accept", "Content-Length"], prepared.Headers.Select(h => h.Name));
        Assert.Equal([("Host", "api.test"), ("Accept", "*/*"), ("user-agent", "mine")], prepared.ToRequestSpec().Headers.Select(h => (h.Name, h.Value)));
    }
}
