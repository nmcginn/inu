using System.Text;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Core.Tests.Http;
using static Inu.Core.Tests.Collections.OpenCollectionTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M15's acceptance in Core (decision 118): every <c>.bru</c> fixture collection (pinned to
/// <c>@usebruno/lang</c> 0.42.0, fixtures/bruno/README.md) opens as Bruno reads it, every file keeps
/// its text exactly, a malformed file is a located error in the tree, the same collection in either
/// format sends the same requests, changes outside INU are seen, and nothing writes a <c>.bru</c> file yet.
/// </summary>
public sealed class BruCollectionTests(ServerFixture fixture)
{
    private static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
        folder.Items.SelectMany(item => item is CollectionFolder child ? new[] { item }.Concat(All(child)) : [item]);

    private static CollectionRequest Request(CollectionTree collection, string fileName) =>
        All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetFileName(r.Path) == fileName);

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
        return result.Collection!;
    }

    private const string BrunoJson = "{\n  \"version\": \"1\",\n  \"name\": \"c\",\n  \"type\": \"collection\"\n}\n";

    [Theory]
    [InlineData("bru-orders-api", 10)]
    [InlineData("bru-hand-edited", 6)]
    public async Task Every_request_in_every_bru_fixture_collection_reads_without_a_broken_file(string name, int requests)
    {
        var collection = await OpenFixtureAsync(name);

        Assert.Empty(collection.BrokenFiles);
        Assert.Equal(requests, collection.RequestCount);
        Assert.Equal(requests, All(collection.Root).OfType<CollectionRequest>().Count());
        Assert.Equal("Bruno .bru", collection.FormatName);
        Assert.Equal(BruFormat.ReadOnlyReason, collection.ReadOnlyReason);
    }

    [Fact]
    public async Task The_tree_is_in_Bruno_order_folders_by_seq_then_requests_by_seq_named_from_their_meta()
    {
        var collection = await OpenFixtureAsync("bru-orders-api");

        Assert.Equal("Orders API", collection.Name);
        Assert.Equal("1", collection.Version);
        Assert.Equal(["Users", "Forms", "graphql", "realtime", "Health"], collection.Root.Items.Select(i => i.Name));
        var users = Assert.IsType<CollectionFolder>(collection.Root.Items[0]);
        Assert.Equal(["Get user", "Create user", "Delete user"], users.Items.Select(i => i.Name));
        Assert.Equal(1, users.Seq);
        Assert.Same(users, users.Items[0].Parent);
        Assert.Equal(["Ticker", "Orders stream"], ((CollectionFolder)collection.Root.Items[3]).Items.Select(i => i.Name));
    }

    /// <summary>
    /// bru-orders-api is orders-api written as Bruno writes .bru, so each request INU can send
    /// must prepare to exactly what its YAML twin prepares to, notes included, and send the same bytes.
    /// </summary>
    [Fact]
    public async Task Every_bru_request_prepares_and_sends_exactly_as_its_YAML_twin()
    {
        var bru = await OpenFixtureAsync("bru-orders-api");
        var yaml = await OpenFixtureAsync("orders-api");
        var files = new PhysicalFileSystem();
        var compared = 0;
        foreach (var request in All(bru.Root).OfType<CollectionRequest>())
        {
            var relative = Path.ChangeExtension(Path.GetRelativePath(bru.Directory, request.Path), ".yml");
            var twin = All(yaml.Root).OfType<CollectionRequest>().Single(r => Path.GetRelativePath(yaml.Directory, r.Path) == relative);
            Assert.Equal(twin.Name, request.Name);
            Assert.Equal(twin.Kind, request.Kind);
            Assert.Equal(twin.Seq, request.Seq);
            if (request.Kind is not (CollectionRequestKind.Http or CollectionRequestKind.GraphQL))
            {
                continue;
            }

            var fromBru = await CollectionRequestPreparer.PrepareAsync(bru, request, files, Token);
            var fromYaml = await CollectionRequestPreparer.PrepareAsync(yaml, twin, files, Token);
            Assert.True(fromBru.Request!.SendsSameAs(fromYaml.Request!), relative);
            Assert.Equal(fromYaml.Request!.Notes, fromBru.Request.Notes);
            compared++;
        }

        Assert.Equal(8, compared);

        // And on the wire, for the request with the most in it: inherited headers, duplicates, a JSON body.
        var createUser = await CollectionRequestPreparer.PrepareAsync(bru, Request(bru, "create-user.bru"), files, Token);
        var spec = createUser.Request!.ToRequestSpec() with { Url = fixture.Server.Url("/echo") };
        var echoed = (await Send.Async(spec, createUser.Request.Options)).BodyText();
        Assert.Contains("\r\nX-Client: users-folder\r\nX-Team: payments\r\nContent-Type: application/json\r\nX-Request-Id: abc-123\r\nx-dup: 1\r\nx-dup: 2\r\n", echoed, StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\n{\n  \"name\": \"Ada\",\n  \"tags\": [\"admin\", \"ops\"]\n}", echoed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_reads_into_its_method_URL_parameters_headers_body_auth_and_settings_as_Bruno_reads_them()
    {
        var collection = await OpenFixtureAsync("bru-orders-api");

        var getUser = Request(collection, "get-user.bru");
        Assert.Equal("GET", getUser.Method);
        Assert.Equal("http://localhost:8080/users/:id/orders/:orderId", getUser.Url);
        Assert.Equal([new CollectionParam("id", "42", CollectionParamKind.Path, true), new CollectionParam("orderId", "", CollectionParamKind.Path, true)], getUser.Params);
        Assert.True(getUser.Auth.IsInherit);
        Assert.Equal(new CollectionRequestSettings(FollowRedirects: false, MaxRedirects: 5, TimeoutMs: 2500), getUser.Settings);

        var createUser = Request(collection, "create-user.bru");
        Assert.Equal("{{baseUrl}}/users?notify=true", createUser.Url);
        Assert.Equal(
            [new("Content-Type", "application/json", true), new("X-Request-Id", "abc-123", true), new("x-dup", "1", true), new("x-dup", "2", true), new("X-Trace", "on", false)],
            createUser.Headers);
        Assert.Equal(CollectionBodyKind.Json, createUser.Body.Kind);
        Assert.Equal("{\n  \"name\": \"Ada\",\n  \"tags\": [\"admin\", \"ops\"]\n}", createUser.Body.Data);
        Assert.True(createUser.HasScripts);
        Assert.True(createUser.HasVariables);
        Assert.True(createUser.HasAssertions);
        Assert.Equal("# Create user\nCreates a user and returns it.", createUser.Docs);

        Assert.Equal("basic", Request(collection, "delete-user.bru").Auth.Mode);
        var users = (CollectionFolder)collection.Root.Items[0];
        Assert.Equal("bearer", users.Defaults.Auth!.Mode);
        Assert.Equal([new("X-Team", "payments", true), new("X-Client", "users-folder", true)], users.Defaults.Headers);
        Assert.Equal([new("X-Client", "inu-fixtures", true), new("X-Debug", "1", false)], collection.Defaults.Headers);
        Assert.True(collection.Defaults.HasVariables);
        Assert.True(collection.Defaults.Auth!.IsNone);
    }

    [Fact]
    public async Task Form_multipart_file_and_GraphQL_bodies_keep_their_fields_files_and_query()
    {
        var collection = await OpenFixtureAsync("bru-orders-api");

        var login = Request(collection, "login.bru").Body;
        Assert.Equal(CollectionBodyKind.FormUrlEncoded, login.Kind);
        Assert.Equal(
            [new("user name", "ada lovelace", true), new("password", "p@ss&word=*.-_~!", true), new("city", "Zürich 🐕", true), new("remember", "true", false)],
            login.Fields);

        var avatar = Request(collection, "upload-avatar.bru").Body;
        Assert.Equal(CollectionBodyKind.MultipartForm, avatar.Kind);
        Assert.Equal([new("caption", "me", true), new("file", "", true)], avatar.Fields);

        var raw = Request(collection, "upload-raw.bru").Body;
        Assert.Equal([new CollectionBodyFile("forms/data/avatar.bin", "image/png", true), new CollectionBodyFile("forms/data/other.bin", "", false)], raw.Files);

        var me = Request(collection, "me.bru");
        Assert.Equal(CollectionRequestKind.GraphQL, me.Kind);
        Assert.Equal("query Me($first: Int) {\n  me { id name orders(first: $first) { id } }\n}", me.Body.GraphQLQuery);
        Assert.StartsWith("{\n  // how many orders\n  \"first\": 10,", me.Body.GraphQLVariables, StringComparison.Ordinal);

        Assert.Equal(CollectionRequestKind.WebSocket, Request(collection, "ticker.bru").Kind);
        Assert.Equal("ws://localhost:8080/ticker", Request(collection, "ticker.bru").Url);
        var grpc = Request(collection, "orders-stream.bru");
        Assert.Equal((CollectionRequestKind.Grpc, "localhost:50051", "/orders.Orders/Stream"), (grpc.Kind, grpc.Url, grpc.Method));
    }

    [Theory]
    // filestore's trim and filter of each block's list.
    [InlineData("settings {\n  omitHeaders: [\n    User-Agent\n      Accept   \n  ]\n}\n", new[] { "User-Agent", "Accept" })]
    // A single name isn't a list, so Bruno has nothing to leave out.
    [InlineData("settings {\n  omitHeaders: User-Agent\n}\n", new string[0])]
    // In one block, lodash's merge writes a later list over an earlier one item by item ...
    [InlineData("settings {\n  omitHeaders: [\n    A\n    B\n  ]\n  omitHeaders: [\n    C\n  ]\n}\n", new[] { "C", "B" })]
    // ... and a later single value replaces it.
    [InlineData("settings {\n  omitHeaders: [\n    A\n  ]\n  omitHeaders: B\n}\n", new string[0])]
    // Across blocks, BruFile's merge joins the lists.
    [InlineData("settings {\n  omitHeaders: [\n    A\n  ]\n}\n\nsettings {\n  timeout: 5\n}\n\nsettings {\n  omitHeaders: [\n    B\n  ]\n}\n", new[] { "A", "B" })]
    public void OmitHeaders_is_read_as_bruToJson_and_its_merges_read_it(string settings, string[] expected)
    {
        var (request, error) = BruReader.ReadRequest("r.bru", "meta {\n  name: r\n  type: http\n}\n\nget {\n  url: http://api.test/\n}\n\n" + settings);

        Assert.Null(error);
        Assert.Equal(expected, request!.OmitHeaders);
    }

    [Fact]
    public async Task A_bru_request_and_its_YAML_twin_leave_out_the_same_defaults_with_the_same_note()
    {
        var bru = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("r.bru", "meta {\n  name: r\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://api.test/\n  body: none\n  auth: none\n}\n\nheaders {\n  Accept: text/plain\n}\n\nsettings {\n  encodeUrl: true\n  timeout: 0\n  omitHeaders: [\n    User-Agent\n    Accept\n  ]\n}\n"));
        var yaml = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: c\n"),
            ("r.yml", "info:\n  name: r\n  type: http\n  seq: 1\n\nhttp:\n  method: GET\n  url: http://api.test/\n  headers:\n    - name: Accept\n      value: text/plain\n  auth: none\n\nsettings:\n  encodeUrl: true\n  timeout: 0\n  omitHeaders:\n    - User-Agent\n    - Accept\n"));
        var files = new PhysicalFileSystem();

        var fromBru = (await CollectionRequestPreparer.PrepareAsync(bru, Request(bru, "r.bru"), files, Token)).Request!;
        var fromYaml = (await CollectionRequestPreparer.PrepareAsync(yaml, Request(yaml, "r.yml"), files, Token)).Request!;

        Assert.True(fromBru.SendsSameAs(fromYaml));
        Assert.Equal(fromYaml.Notes, fromBru.Notes);
        Assert.Equal([("Host", "api.test"), ("Accept", "text/plain")], fromBru.ToRequestSpec().Headers.Select(h => (h.Name, h.Value)));
        Assert.Contains("User-Agent isn't sent: the request's omitHeaders setting leaves it out", Assert.Single(fromBru.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hand_written_bru_reads_quoted_names_multiline_values_annotations_lists_CRLF_a_BOM_and_Unicode_names()
    {
        var collection = await OpenFixtureAsync("bru-hand-edited");
        Assert.Equal("Hand-edited (.bru)", collection.Name);

        var quoting = Request(collection, "quoting.bru");
        Assert.Equal(
            [
                new("X-Weird: key", "colon in the name", true),
                new("say \"hi\"", "quoted quotes", true),
                new("X-Request-Id", "padded value", true),
                new("X-Brace", "{not a block}", true),
                new("X-Multi", "first line\nsecond line", true),
                new("X Disabled", "off", false),
            ],
            quoting.Headers);
        Assert.Equal(CollectionBodyKind.Text, quoting.Body.Kind);
        Assert.Equal("line one\n  indented line\n}still text: a brace not at the start of a line\n\nafter a blank line", quoting.Body.Data);

        // Bruno's coercions: parseInt(1500.9), "yes" isn't "true", Number("0x10").
        Assert.Equal(new CollectionRequestSettings(FollowRedirects: false, MaxRedirects: 16, TimeoutMs: 1500), quoting.Settings);
        Assert.Equal(["User-Agent", "X-Brace"], quoting.OmitHeaders);

        var crlf = Request(collection, "crlf.bru");
        Assert.Equal(("PUT", "http://localhost:8080/crlf"), (crlf.Method, crlf.Url));
        Assert.Equal([new CollectionHeader("X-Line-Endings", "crlf", true)], crlf.Headers);
        Assert.Equal("{\n  \"endings\": \"crlf\"\n}", crlf.Body.Data);

        Assert.Equal("Byte order mark", Request(collection, "bom.bru").Name);

        var japanese = (CollectionFolder)collection.Root.Items.Single(i => i.Name == "ユーザー");
        Assert.Equal([new CollectionHeader("Accept-Language", "ja", true)], japanese.Defaults.Headers);
        var get = Assert.IsType<CollectionRequest>(Assert.Single(japanese.Items));
        Assert.Equal(("ユーザーを取得", "http://[::1]:8080/ユーザー/:id?名前=値"), (get.Name, get.Url));
        Assert.Equal([new("名前", "値", CollectionParamKind.Query, true), new("id", "七", CollectionParamKind.Path, true)], get.Params);
    }

    [Fact]
    public async Task Older_blocks_a_custom_method_and_blocks_INU_does_not_use_read_as_Bruno_reads_them()
    {
        var collection = await OpenFixtureAsync("bru-hand-edited");

        // `get{`, the old `query` block, two headers blocks joined, and the untyped `body` block, which is JSON.
        var legacy = Request(collection, "legacy.bru");
        Assert.Equal(("GET", "http://localhost:8080/legacy"), (legacy.Method, legacy.Url));
        Assert.Equal(CollectionRequestKind.Http, legacy.Kind);
        Assert.Equal([new("page", "2", CollectionParamKind.Query, true), new("draft", "true", CollectionParamKind.Query, false)], legacy.Params);
        Assert.Equal([new CollectionHeader("X-First", "1", true), new CollectionHeader("X-Second", "2", true)], legacy.Headers);
        Assert.Equal((CollectionBodyKind.Json, "{\"legacy\": true}"), (legacy.Body.Kind, legacy.Body.Data));

        var purge = Request(collection, "custom-method.bru");
        Assert.Equal(("PURGE", "http://[::1]:8080/cache", "oauth2"), (purge.Method, purge.Url, purge.Auth.Mode));
        Assert.True(purge.HasScripts);
        Assert.True(purge.HasVariables);

        // The collection.bru's query block is Bruno's, and Bruno drops it; its headers are the collection's.
        Assert.Equal([new CollectionHeader("X-Owner", "payments", true)], collection.Defaults.Headers);
    }

    [Fact]
    public async Task Names_Bruno_reads_and_never_uses_are_kept_as_written_with_their_lines()
    {
        var collection = await OpenFixtureAsync("bru-hand-edited");

        var unknown = Request(collection, "legacy.bru").File.UnknownBlocks;
        Assert.Equal([new UnknownBlock("meta.owner", 4, "owner: payments"), new UnknownBlock("get.retry", 9, "retry: 3")], unknown);
        Assert.Empty(Request(collection, "quoting.bru").File.UnknownBlocks);
    }

    [Fact]
    public async Task Ignored_folders_environments_and_files_that_are_not_bru_are_left_out()
    {
        var collection = await OpenFixtureAsync("bru-hand-edited");
        var paths = All(collection.Root).Select(i => Path.GetRelativePath(collection.Directory, i.Path).Replace('\\', '/')).ToList();

        Assert.DoesNotContain(paths, p => p.StartsWith("scratch", StringComparison.Ordinal) || p.StartsWith("node_modules", StringComparison.Ordinal) || p.StartsWith("environments", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.EndsWith(".md", StringComparison.Ordinal) || p.EndsWith(".yml", StringComparison.Ordinal));
        Assert.Equal(["ユーザー", "Quoting and multiline values", "Legacy blocks", "Purge cache", "CRLF line endings", "Byte order mark"], collection.Root.Items.Select(i => i.Name));
    }

    [Theory]
    [InlineData("bru-orders-api")]
    [InlineData("bru-hand-edited")]
    public async Task Every_file_read_keeps_its_text_exactly_as_on_disk(string name)
    {
        var collection = await OpenFixtureAsync(name);
        var files = All(collection.Root).OfType<CollectionRequest>().Select(r => r.File)
            .Concat(All(collection.Root).OfType<CollectionFolder>().Select(f => f.File).OfType<CollectionFile>())
            .Append(collection.File)
            .ToList();

        Assert.True(files.Count > 7);
        Assert.Contains(files, f => Path.GetFileName(f.Path) == "collection.bru");
        foreach (var file in files)
        {
            var bytes = await File.ReadAllBytesAsync(file.Path, Token);
            var bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
            Assert.Equal(Encoding.UTF8.GetString(bytes, bom, bytes.Length - bom), file.Source);
            Assert.Null(file.Document);
        }
    }

    [Fact]
    public async Task A_malformed_file_is_a_broken_item_with_its_file_line_and_column_and_the_rest_still_open()
    {
        var collection = await OpenFixtureAsync("bru-broken");
        var broken = collection.BrokenFiles.ToDictionary(b => Path.GetFileName(b.Path), b => b.Error);

        Assert.Equal(["good.bru", "inside.bru"], All(collection.Root).OfType<CollectionRequest>().Select(r => Path.GetFileName(r.Path)).Order(StringComparer.Ordinal));
        Assert.Equal(
            "unknown-block.bru, line 11, column 1: 'x-team' isn't a block Bruno reads in a request file, so Bruno can't open this file either.",
            broken["unknown-block.bru"].ToString());
        Assert.Equal((6, 1), (broken["unclosed.bru"].Line, broken["unclosed.bru"].Column));
        Assert.Contains("headers block isn't closed", broken["unclosed.bru"].Message, StringComparison.Ordinal);
        Assert.Equal((4, 3), (broken["indented-brace.bru"].Line, broken["indented-brace.bru"].Column));
        Assert.Contains("very start of its line", broken["indented-brace.bru"].Message, StringComparison.Ordinal);
        Assert.Equal((8, 3), (broken["space-in-name.bru"].Line, broken["space-in-name.bru"].Column));
        Assert.Contains("double quotes", broken["space-in-name.bru"].Message, StringComparison.Ordinal);
        Assert.Equal((8, 9), (broken["unknown-body.bru"].Line, broken["unknown-body.bru"].Column));
        Assert.Contains("'jsn'", broken["unknown-body.bru"].Message, StringComparison.Ordinal);
        Assert.Equal((3, 9), (broken["app.bru"].Line, broken["app.bru"].Column));
        Assert.Contains("Bruno app", broken["app.bru"].Message, StringComparison.Ordinal);
        Assert.Equal((11, 1), (broken["unclosed-text.bru"].Line, broken["unclosed-text.bru"].Column));

        // A broken folder.bru: the folder still opens, named after its directory, with the error first.
        var folder = collection.Root.Items.OfType<CollectionFolder>().Single();
        Assert.Equal("bad-folder", folder.Name);
        Assert.Equal((1, 1), (Assert.IsType<CollectionBrokenFile>(folder.Items[0]).Error.Line, 1));
        Assert.Equal("Inside a bad folder", Assert.IsType<CollectionRequest>(folder.Items[1]).Name);
    }

    [Fact]
    public async Task A_malformed_bruno_json_or_collection_bru_fails_the_open_with_its_line()
    {
        var badJson = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, "bru-broken-root"), new PhysicalFileSystem(), Token);
        Assert.False(badJson.Succeeded);
        Assert.StartsWith("Couldn't open the collection: bruno.json, line 5, column 1: This isn't valid JSON", badJson.Error, StringComparison.Ordinal);

        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "bruno.json"), BrunoJson, Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "collection.bru"), "headers {\n  X-A: 1\n\nsettings {\n  timeout: 1\n}\n", Token);
        var badCollection = await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token);
        Assert.False(badCollection.Succeeded);
        Assert.StartsWith("Couldn't open the collection: collection.bru, line 4, column 1:", badCollection.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_with_both_files_is_read_as_YAML_as_Bruno_reads_it_and_one_with_neither_says_so()
    {
        var both = await CollectionAsync(
            ("opencollection.yml", "opencollection: 1.0.0\ninfo:\n  name: yaml wins\n"),
            ("bruno.json", BrunoJson),
            ("r.bru", "get {\n  url: http://x\n}\n"));
        Assert.Equal(("yaml wins", "OpenCollection YAML", 0), (both.Name, both.FormatName, both.RequestCount));
        Assert.Null(both.ReadOnlyReason);

        var neither = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, "bru-orders-api", "users"), new PhysicalFileSystem(), Token);
        Assert.Contains("has no opencollection.yml or bruno.json", neither.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_or_seq_missing_from_meta_takes_Brunos_defaults_and_an_unknown_type_is_HTTP()
    {
        var collection = await CollectionAsync(
            ("bruno.json", "{}"),
            ("b-empty.bru", ""),
            ("a-no-meta.bru", "post {\n  url: http://x\n  body: none\n}\n"),
            ("c-soap.bru", "meta {\n  name: Soap\n  type: soap\n  seq: 7\n}\n\nmeta {\n  name: Soap again\n}\n"),
            ("d-nan.bru", "meta {\n  name: NaN\n  seq: x\n}\n"));

        Assert.Equal(Path.GetFileName(collection.Directory), collection.Name);
        var requests = collection.Root.Items.Cast<CollectionRequest>().ToDictionary(r => Path.GetFileName(r.Path));
        Assert.Equal(("b-empty", "GET", "", 1d), (requests["b-empty.bru"].Name, requests["b-empty.bru"].Method, requests["b-empty.bru"].Url, requests["b-empty.bru"].Seq));
        Assert.Equal(("a-no-meta", "POST"), (requests["a-no-meta.bru"].Name, requests["a-no-meta.bru"].Method));

        // A second meta block without seq or type sets them to Bruno's defaults again.
        var soap = requests["c-soap.bru"];
        Assert.Equal(("Soap again", CollectionRequestKind.Http, 1d), (soap.Name, soap.Kind, soap.Seq));
        Assert.Equal(1d, requests["d-nan.bru"].Seq);
    }

    [Fact]
    public async Task A_change_to_a_bru_file_or_bruno_json_is_seen_and_read_again_and_other_files_are_not_watched()
    {
        var files = new PhysicalFileSystem();
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("one.bru", "meta {\n  name: One\n}\n\nget {\n  url: http://x/1\n}\n"),
            ("two.bru", "meta {\n  name: Two\n}\n\nget {\n  url: http://x/2\n}\n"),
            ("api/folder.bru", "meta {\n  name: API\n}\n"));

        await File.WriteAllTextAsync(Path.Combine(collection.Directory, "notes.md"), "not watched", Token);
        Assert.False(CollectionFormats.HasChanged(collection, files, out _));

        await File.WriteAllTextAsync(Path.Combine(collection.Directory, "two.bru"), "meta {\n  name: Two, renamed outside INU\n}\n\nget {\n  url: http://x/2\n}\n", Token);
        Assert.True(CollectionFormats.HasChanged(collection, files, out _));
        var reread = (await CollectionFormats.ReopenAsync(collection, files, Token)).Collection!;
        Assert.Equal(1, reread.ReusedRequests);
        Assert.Contains(reread.Root.Items, i => i.Name == "Two, renamed outside INU");

        await File.WriteAllTextAsync(Path.Combine(collection.Directory, "bruno.json"), BrunoJson.Replace("\"c\"", "\"renamed\"", StringComparison.Ordinal), Token);
        Assert.True(CollectionFormats.HasChanged(reread, files, out _));
        Assert.Equal("renamed", (await CollectionFormats.ReopenAsync(reread, files, Token)).Collection!.Name);
    }

    [Fact]
    public async Task Creating_renaming_moving_and_saving_a_bru_request_is_refused_and_leaves_every_file_as_it_was()
    {
        var files = new PhysicalFileSystem();
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("one.bru", "meta {\n  name: One\n  seq: 1\n}\n\nget {\n  url: http://x/1\n}\n"),
            ("api/folder.bru", "meta {\n  name: API\n}\n"));
        var one = Request(collection, "one.bru");
        var api = collection.Root.Items.OfType<CollectionFolder>().Single();
        var before = Directory.GetFiles(collection.Directory, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

        var results = new[]
        {
            await CollectionEditor.CreateRequestAsync(collection, collection.Root, "New", "new", "GET", "http://x", files, Token),
            await CollectionEditor.RenameRequestAsync(one, "Renamed", "renamed", files, Token),
            await CollectionEditor.MoveRequestAsync(collection, one, api, files, Token),
            await CollectionEditor.SaveRequestAsync(one, CollectionRequestContent.Of(one) with { Url = "http://x/edited" }, files, Token),
        };

        Assert.All(results, r => Assert.Equal(BruFormat.ReadOnlyReason, r.Error));
        Assert.Equal(before, Directory.GetFiles(collection.Directory, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText));
    }

    [Fact]
    public async Task Saving_a_history_entry_into_a_bru_collection_is_refused_by_name()
    {
        var collection = await CollectionAsync(("bruno.json", BrunoJson), ("api/folder.bru", "meta {\n  name: API\n}\n"));
        var store = Store(NewDirectory());
        var entry = await store.GetAsync(await store.SaveAsync(Record()));

        var result = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Combine(collection.Directory, "api"), "saved", new PhysicalFileSystem(), Token);

        Assert.Equal($"{collection.Directory} is a .bru collection. {BruFormat.ReadOnlyReason}", result.Error);
        Assert.False(File.Exists(Path.Combine(collection.Directory, "api", "saved.bru")));
        Assert.False(File.Exists(Path.Combine(collection.Directory, "api", "saved.yml")));
    }
}
