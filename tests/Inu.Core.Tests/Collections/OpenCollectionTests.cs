using System.Text;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M8's acceptance in Core: every fixture collection opens (fixtures/bruno/README.md names the
/// Bruno version they're pinned to), blocks INU doesn't understand stay in the model as written,
/// and a malformed file is a located error in the tree, never a crash.
/// </summary>
public sealed class OpenCollectionTests
{
    public static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "bruno");

    public static async Task<CollectionTree> OpenFixtureAsync(string name)
    {
        var result = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, name), new PhysicalFileSystem(), Token);
        Assert.True(result.Succeeded, result.Error);
        return result.Collection!;
    }

    private static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
        folder.Items.SelectMany(item => item is CollectionFolder child ? new[] { item }.Concat(All(child)) : [item]);

    private static CollectionRequest Request(CollectionTree collection, string fileName) =>
        All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetFileName(r.Path) == fileName);

    [Theory]
    [InlineData("orders-api", 10)]
    [InlineData("hand-edited", 5)]
    public async Task Every_request_in_every_fixture_collection_reads_without_a_broken_file(string name, int requests)
    {
        var collection = await OpenFixtureAsync(name);

        Assert.Empty(collection.BrokenFiles);
        Assert.Equal(requests, collection.RequestCount);
        Assert.Equal(requests, All(collection.Root).OfType<CollectionRequest>().Count());
    }

    [Fact]
    public async Task The_tree_is_in_Bruno_order_folders_by_seq_then_requests_by_seq()
    {
        var collection = await OpenFixtureAsync("orders-api");

        Assert.Equal("Orders API", collection.Name);
        Assert.Equal("1", collection.Version);
        Assert.Equal("OpenCollection YAML", collection.FormatName);
        Assert.Equal(["Users", "Forms", "graphql", "realtime", "Health"], collection.Root.Items.Select(i => i.Name));
        var users = Assert.IsType<CollectionFolder>(collection.Root.Items[0]);
        Assert.Equal(["Get user", "Create user", "Delete user"], users.Items.Select(i => i.Name));
        Assert.Same(users, users.Items[0].Parent);
        Assert.Equal([collection.Root, users], users.PathFromRoot());
    }

    [Fact]
    public async Task A_request_reads_into_its_method_URL_headers_body_auth_and_settings_as_Bruno_reads_them()
    {
        var collection = await OpenFixtureAsync("orders-api");
        var create = Request(collection, "create-user.yml");

        Assert.Equal(CollectionRequestKind.Http, create.Kind);
        Assert.Equal(2, create.Seq);
        Assert.Equal("POST", create.Method);
        Assert.Equal("{{baseUrl}}/users?notify=true", create.Url);
        Assert.Equal(
            [
                new CollectionHeader("Content-Type", "application/json", true),
                new CollectionHeader("X-Request-Id", "abc-123", true),
                new CollectionHeader("x-dup", "1", true),
                new CollectionHeader("x-dup", "2", true),
                new CollectionHeader("X-Trace", "on", false),
            ],
            create.Headers);
        Assert.Equal(CollectionBodyKind.Json, create.Body.Kind);
        Assert.Equal("{\n  \"name\": \"Ada\",\n  \"tags\": [\"admin\", \"ops\"]\n}", create.Body.Data);
        Assert.True(create.Auth.IsInherit);
        Assert.True(create.HasScripts);
        Assert.True(create.HasVariables);
        Assert.True(create.HasAssertions);
        Assert.Equal("# Create user\nCreates a user and returns it.", create.Docs);
        Assert.Equal(new CollectionRequestSettings(true, 5, null), create.Settings);

        var get = Request(collection, "get-user.yml");
        Assert.Equal(new CollectionRequestSettings(false, 5, 2500), get.Settings);
        Assert.Equal([new CollectionParam("id", "42", CollectionParamKind.Path, true), new CollectionParam("orderId", "", CollectionParamKind.Path, true)], get.Params);

        Assert.Equal("basic", Request(collection, "delete-user.yml").Auth.Mode);
        Assert.True(Request(collection, "health.yml").Auth.IsNone);

        var users = Assert.IsType<CollectionFolder>(collection.Root.Items[0]);
        Assert.Equal("bearer", users.Defaults.Auth!.Mode);
        Assert.Equal([new CollectionHeader("X-Client", "inu-fixtures", true), new CollectionHeader("X-Debug", "1", false)], collection.Defaults.Headers);
        Assert.True(collection.Defaults.HasVariables);
    }

    [Fact]
    public async Task Form_multipart_file_and_GraphQL_bodies_keep_their_fields_files_and_query()
    {
        var collection = await OpenFixtureAsync("orders-api");

        var login = Request(collection, "login.yml").Body;
        Assert.Equal(CollectionBodyKind.FormUrlEncoded, login.Kind);
        Assert.Equal(new CollectionFormField("remember", "true", false), login.Fields[2]);
        Assert.Equal("Zürich 🐕", login.Fields[3].Value);

        var avatar = Request(collection, "upload-avatar.yml").Body;
        Assert.Equal(CollectionBodyKind.MultipartForm, avatar.Kind);
        Assert.Equal(["caption", "file"], avatar.Fields.Select(f => f.Name));

        var raw = Request(collection, "upload-raw.yml").Body;
        Assert.Equal([new CollectionBodyFile("forms/data/avatar.bin", "image/png", true), new CollectionBodyFile("forms/data/other.bin", "", false)], raw.Files);

        var me = Request(collection, "me.yml");
        Assert.Equal(CollectionRequestKind.GraphQL, me.Kind);
        Assert.StartsWith("query Me($first: Int) {", me.Body.GraphQLQuery, StringComparison.Ordinal);
        Assert.Contains("// how many orders", me.Body.GraphQLVariables, StringComparison.Ordinal);

        Assert.Equal(CollectionRequestKind.WebSocket, Request(collection, "ticker.yml").Kind);
        Assert.Equal(CollectionRequestKind.Grpc, Request(collection, "orders-stream.yml").Kind);
    }

    [Fact]
    public async Task Hand_written_YAML_reads_comments_flow_style_quoting_CRLF_a_BOM_and_Unicode_names()
    {
        var collection = await OpenFixtureAsync("hand-edited");

        var flow = Request(collection, "flow-and-comments.yml");
        Assert.Equal("PATCH", flow.Method);
        Assert.Equal("http://localhost:8080/items/1?q=a b", flow.Url);
        Assert.Equal(
            [("Accept", "*/*"), ("X-Single", "it's"), ("X-Plain-Number", "1"), ("X-Hex", "31"), ("X-Bool", "true"), ("X-Empty", ""), ("X-Null", ""), ("X-Escapes", "tab\thereé")],
            flow.Headers.Select(h => (h.Name, h.Value)));
        Assert.Equal("folded text on two lines\nand a paragraph", flow.Body.Data);
        // "false" as a string is still false to Bruno's toBool.
        Assert.False(flow.Settings.FollowRedirects);
        Assert.Equal(1500, flow.Settings.TimeoutMs);
        // Only the strings, trimmed, as filestore reads omitHeaders: 7, "", and ~ are nothing to Bruno.
        Assert.Equal(["user-agent", "accept"], flow.OmitHeaders);

        Assert.Equal("<a>\n  <b>1</b>\n</a>\n", Request(collection, "crlf.yml").Body.Data);
        Assert.Equal("Byte order mark", Request(collection, "bom.yml").Name);

        var japanese = Request(collection, "取得.yml");
        Assert.Equal("ユーザーを取得", japanese.Name);
        Assert.Equal("ユーザー", japanese.Parent!.Name);
        Assert.Equal("http://[::1]:8080/ユーザー/取得?名前=柴犬", japanese.Url);
    }

    [Fact]
    public async Task Ignored_folders_environments_and_files_that_are_not_requests_are_left_out()
    {
        var collection = await OpenFixtureAsync("hand-edited");
        var paths = All(collection.Root).Select(i => Path.GetRelativePath(collection.Directory, i.Path).Replace('\\', '/')).ToList();

        Assert.DoesNotContain(paths, p => p.StartsWith("scratch", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.StartsWith("node_modules", StringComparison.Ordinal));
        Assert.DoesNotContain(paths, p => p.StartsWith("environments", StringComparison.Ordinal));
        Assert.DoesNotContain("notes.yaml", paths);
        Assert.DoesNotContain("README.md", paths);
    }

    [Theory]
    [InlineData("  omitHeaders:\n    - User-Agent\n    - '  Accept  '\n    - \"\"\n    - true\n    - [Nested]\n", new[] { "User-Agent", "Accept" })]
    [InlineData("  omitHeaders:\n    - \"1\"\n    - 1\n    - |-\n      X-Block\n", new[] { "1", "X-Block" })]
    [InlineData("  omitHeaders: [\" X-Flow \", 0x1F, ~, null]\n", new[] { "X-Flow" })]
    [InlineData("  omitHeaders: User-Agent\n", new string[0])]
    [InlineData("  omitHeaders: []\n", new string[0])]
    [InlineData("  omitHeaders: { User-Agent: true }\n", new string[0])]
    public void OmitHeaders_is_a_list_s_string_items_trimmed_and_anything_else_is_nothing_as_Bruno_reads_it(string yaml, string[] expected)
    {
        var (request, error) = Inu.Core.Collections.OpenCollection.OpenCollectionReader.ReadRequest(
            "r.yml", "info:\n  name: r\n  type: http\nhttp:\n  method: GET\n  url: http://api.test/\nsettings:\n" + yaml);

        Assert.Null(error);
        Assert.Equal(expected, request!.OmitHeaders);
    }

    [Fact]
    public async Task Blocks_INU_does_not_understand_are_kept_in_the_model_exactly_as_written()
    {
        var collection = await OpenFixtureAsync("hand-edited");
        var unknown = Request(collection, "unknown-keys.yml").File.UnknownBlocks;

        Assert.Equal(["info.owner", "http.retry", "settings.cache", "x-team"], unknown.Select(u => u.KeyPath));
        Assert.Equal("retry:\n    attempts: 3\n    backoff: exponential", unknown[1].Text);
        Assert.Equal(10, unknown[1].Line);
        Assert.Equal("x-team:\n  name: payments\n  tags: [a, b]", unknown[3].Text);

        // Examples are Bruno's, so they are known, not unknown; their text is still in the document.
        var file = Request(collection, "unknown-keys.yml").File;
        Assert.Contains("data: '{\"ok\":true}'", file.Source, StringComparison.Ordinal);

        var root = collection.File.UnknownBlocks;
        Assert.Equal(["x-owner"], root.Select(u => u.KeyPath));
        Assert.Equal("x-owner:                 # a block Bruno doesn't write\n  team: payments\n  oncall: [alice, bob]", root[0].Text);

        Assert.Equal(["x-retry"], Request(collection, "flow-and-comments.yml").File.UnknownBlocks.Select(u => u.KeyPath));
    }

    [Fact]
    public async Task The_document_keeps_the_file_text_exactly_so_saving_can_start_from_it()
    {
        var collection = await OpenFixtureAsync("hand-edited");
        var crlf = Request(collection, "crlf.yml");

        var onDisk = await File.ReadAllTextAsync(crlf.Path, Token);
        Assert.Contains("\r\n", onDisk, StringComparison.Ordinal);
        Assert.Equal(onDisk, crlf.File.Source);
    }

    [Theory]
    [InlineData("orders-api")]
    [InlineData("hand-edited")]
    [InlineData("oauth2-api")]
    public async Task Every_file_read_keeps_its_text_exactly_as_on_disk(string name)
    {
        var collection = await OpenFixtureAsync(name);
        var files = All(collection.Root).OfType<CollectionRequest>().Select(r => r.File)
            .Concat(All(collection.Root).OfType<CollectionFolder>().Select(f => f.File).OfType<CollectionFile>())
            .Append(collection.File)
            .ToList();

        Assert.True(files.Count > 5);
        foreach (var file in files)
        {
            var bytes = await File.ReadAllBytesAsync(file.Path, Token);
            var bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
            Assert.Equal(Encoding.UTF8.GetString(bytes, bom, bytes.Length - bom), file.Source);
        }
    }

    [Fact]
    public async Task A_malformed_file_is_a_broken_item_with_its_file_line_and_column_and_the_rest_still_open()
    {
        var collection = await OpenFixtureAsync("broken");
        var broken = collection.BrokenFiles.ToDictionary(b => Path.GetFileName(b.Path), b => b.Error);

        Assert.Equal(1 + 1, collection.RequestCount);
        Assert.Equal("Good", collection.Root.Items.OfType<CollectionRequest>().Single().Name);
        Assert.Equal((3, 1), (broken["tab-indent.yml"].Line, broken["tab-indent.yml"].Column));
        Assert.Contains("tab", broken["tab-indent.yml"].Message, StringComparison.Ordinal);
        Assert.Equal((2, 9), (broken["unclosed-quote.yml"].Line, broken["unclosed-quote.yml"].Column));
        Assert.Equal(1, broken["no-type.yml"].Line);
        Assert.Contains("info.type", broken["no-type.yml"].Message, StringComparison.Ordinal);
        Assert.Equal((9, 5), (broken["headers-not-a-list.yml"].Line, broken["headers-not-a-list.yml"].Column));
        Assert.Equal((7, 3), (broken["duplicate-key.yml"].Line, broken["duplicate-key.yml"].Column));
        Assert.Equal((9, 11), (broken["unknown-body.yml"].Line, broken["unknown-body.yml"].Column));
        Assert.Contains("'jsn'", broken["unknown-body.yml"].Message, StringComparison.Ordinal);
        Assert.Contains("'soap'", broken["unknown-type.yml"].Message, StringComparison.Ordinal);
        Assert.Contains("empty", broken["empty.yml"].Message, StringComparison.Ordinal);
        Assert.Equal("unknown-type.yml, line 3, column 9: 'soap' isn't a request type INU knows. Bruno writes http, graphql, grpc, or websocket here.", broken["unknown-type.yml"].ToString());

        // A broken folder.yml: the folder still opens, named after its directory, with the error first.
        var folder = collection.Root.Items.OfType<CollectionFolder>().Single();
        Assert.Equal("bad-folder", folder.Name);
        Assert.IsType<CollectionBrokenFile>(folder.Items[0]);
        Assert.Equal("Inside a bad folder", Assert.IsType<CollectionRequest>(folder.Items[1]).Name);
    }

    [Fact]
    public async Task A_malformed_collection_file_fails_the_open_with_its_line()
    {
        var result = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, "broken-root"), new PhysicalFileSystem(), Token);

        Assert.False(result.Succeeded);
        Assert.StartsWith("Couldn't open the collection: opencollection.yml, line 4, column 4:", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_with_no_collection_says_so_by_name()
    {
        var none = await CollectionFormats.OpenAsync(Path.Combine(Fixtures, "orders-api", "users"), new PhysicalFileSystem(), Token);

        Assert.Contains("has no opencollection.yml or bruno.json", none.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_a_broken_item_saying_why()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: x\n", Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "locked.yml"), "info:\n  type: http\n", Token);

        var result = await CollectionFormats.OpenAsync(directory, new UnreadableFileSystem("locked.yml"), Token);

        var broken = Assert.Single(result.Collection!.BrokenFiles);
        Assert.Equal("locked.yml: Couldn't be read: Access to the path is denied.", broken.Error.ToString());
    }

    [Fact]
    public async Task Invalid_UTF_8_reads_as_replacement_characters_as_Bruno_reads_it()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: x\n", Token);
        await File.WriteAllBytesAsync(Path.Combine(directory, "latin1.yml"), [.. "info:\n  name: Caf"u8, 0xE9, .. "\n  type: http\n"u8], Token);

        var collection = (await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token)).Collection!;

        Assert.Equal("Caf\uFFFD", collection.Root.Items.OfType<CollectionRequest>().Single().Name);
    }

    [Fact]
    public async Task Folders_are_ordered_by_name_and_then_moved_to_their_seq_as_Bruno_does()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: x\n", Token);
        foreach (var (name, seq) in new[] { ("alpha", (int?)null), ("bravo", 1), ("charlie", null), ("delta", 2), ("echo", 9) })
        {
            Directory.CreateDirectory(Path.Combine(directory, name));
            if (seq is { } s)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, name, "folder.yml"), $"info:\n  name: {name}\n  type: folder\n  seq: {s}\n", Token);
            }
        }

        var collection = (await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token)).Collection!;

        Assert.Equal(["bravo", "delta", "alpha", "charlie", "echo"], collection.Root.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task A_folder_that_is_a_symbolic_link_is_left_out_so_a_link_back_up_cannot_loop()
    {
        var directory = NewDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "real"));
        await File.WriteAllTextAsync(Path.Combine(directory, "opencollection.yml"), "opencollection: 1.0.0\ninfo:\n  name: x\n", Token);
        await File.WriteAllTextAsync(Path.Combine(directory, "real", "r.yml"), "info:\n  name: r\n  type: http\n", Token);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(directory, "real", "loop"), directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows without developer mode can't make one; nothing to check there.
            return;
        }

        var collection = (await CollectionFormats.OpenAsync(directory, new PhysicalFileSystem(), Token)).Collection!;

        var real = Assert.IsType<CollectionFolder>(Assert.Single(collection.Root.Items));
        Assert.Equal(["r"], real.Items.Select(i => i.Name));
        Assert.Equal(1, collection.RequestCount);
    }

    /// <summary>The real disk, except that one file name can't be read.</summary>
    private sealed class UnreadableFileSystem(string fileName) : IFileSystem
    {
        private readonly PhysicalFileSystem _disk = new();

        public void CreateDirectory(string path) => _disk.CreateDirectory(path);

        public bool FileExists(string path) => _disk.FileExists(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) => _disk.WriteAllBytesAsync(path, bytes, cancellationToken);

        public Stream CreateFile(string path) => _disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) =>
            Path.GetFileName(path) == fileName ? throw new UnauthorizedAccessException("Access to the path is denied.") : _disk.ReadAllBytesAsync(path, cancellationToken);

        public IReadableFile OpenRead(string path) => _disk.OpenRead(path);

        public ITemporaryFile CreateTemporaryFile(string directory) => _disk.CreateTemporaryFile(directory);

        public IReadOnlyList<string> ListFiles(string directory) => _disk.ListFiles(directory);

        public IReadOnlyList<FileStamp> ListFileStamps(string directory) => _disk.ListFileStamps(directory);

        public IReadOnlyList<string> ListDirectories(string directory) => _disk.ListDirectories(directory);

        public void Move(string source, string destination) => _disk.Move(source, destination);

        public void Replace(string source, string destination) => _disk.Replace(source, destination);

        public void DeleteFile(string path) => _disk.DeleteFile(path);

        public void DeleteEmptyDirectory(string path) => _disk.DeleteEmptyDirectory(path);
    }

    internal static string Utf8(ReadOnlyMemory<byte> bytes) => Encoding.UTF8.GetString(bytes.Span);
}
