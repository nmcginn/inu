using System.Text;
using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Http;
using Inu.Core.Storage;
using static Inu.Core.Tests.Collections.CollectionEditorTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M23's acceptance in Core (decision 121): everything M9 accepts for YAML holds for <c>.bru</c>. A
/// new request file is what <c>jsonToBru</c> writes; create, rename, move, and Save each change one
/// file, an existing one only where the change is, so every <c>.bru</c> fixture round-trips through
/// each edit; a history entry saved into a <c>.bru</c> collection sends the request that was sent,
/// with secret headers as variables (decisions 92, 104); and what a <c>.bru</c> file can't hold is
/// said, never written differently.
/// </summary>
public sealed class BruWriteTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static string Fixture(params string[] path) => File.ReadAllText(Path.Combine([OpenCollectionTests.Fixtures, .. path]));

    private static NewHttpRequest Request(string name, int seq, string method, string url) => new()
    {
        Name = name,
        Seq = seq,
        Method = method,
        Url = url,
        EncodeUrl = true,
        FollowRedirects = true,
        MaxRedirects = 5,
    };

    private static async Task<string> SaveAsync(CollectionRequest request, CollectionRequestContent content)
    {
        var result = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        return await File.ReadAllTextAsync(request.Path, Token);
    }

    /// <summary>A copy of a fixture collection, and one of its requests.</summary>
    private static async Task<(string Root, CollectionTree Collection, CollectionRequest Request)> OpenRequestAsync(string fixture, string file)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        return (root, collection, CollectionEditorTests.Request(collection, file));
    }

    /// <summary>A .bru collection of the files given.</summary>
    private static async Task<(string Root, CollectionTree Collection)> CollectionAsync(params (string Path, string Text)[] files)
    {
        var root = NewDirectory();
        foreach (var (path, text) in files.Prepend(("bruno.json", "{\n  \"version\": \"1\",\n  \"name\": \"c\",\n  \"type\": \"collection\"\n}\n")))
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        return (root, await OpenAsync(root));
    }

    private static CollectionFolder FolderOf(CollectionTree collection, string relative) =>
        relative.Length == 0 ? collection.Root : All(collection.Root).OfType<CollectionFolder>().Single(f => Relative(collection.Directory, f.Path) == relative);

    // ---- A new file, as jsonToBru writes it ----

    [Fact]
    public void A_request_is_written_as_jsonToBru_writes_the_fixture()
    {
        Assert.Equal(Fixture("bru-orders-api", "health.bru"), BruWriter.HttpRequest(Request("Health", 1, "GET", "http://localhost:8080/health")));
    }

    [Fact]
    public void A_form_is_written_with_its_enabled_fields_first_and_names_quoted_as_getKeyString_quotes_them()
    {
        var written = BruWriter.HttpRequest(Request("Log in", 1, "POST", "http://localhost:8080/login") with
        {
            Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded)
            {
                Fields = [new("remember", "true", false), new("user name", "ada lovelace", true), new("password", "p@ss&word=*.-_~!", true), new("city", "Zürich 🐕", true)],
            },
        });

        Assert.Equal(Fixture("bru-orders-api", "forms", "login.bru"), written);
    }

    [Fact]
    public void A_file_body_is_written_with_the_chosen_file_first_and_its_content_type()
    {
        var written = BruWriter.HttpRequest(Request("Upload raw", 3, "PUT", "http://localhost:8080/raw") with
        {
            Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("forms/data/other.bin", "", false), new("forms/data/avatar.bin", "image/png", true)] },
        });

        Assert.Equal(Fixture("bru-orders-api", "forms", "upload-raw.bru"), written);
    }

    [Fact]
    public void Headers_a_custom_method_a_multiline_value_and_inherited_auth_are_written_as_jsonToBru_writes_them()
    {
        var written = BruWriter.HttpRequest(Request("Purge", 2, "PURGE", "") with
        {
            Headers = [new("X-Off", "no", false), new("say \"hi\"", "a: b {c}", true), new("X-Multi", "one\ntwo", true), new("X-Empty", "", true)],
            Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\n  \"a\": 1\n}\n" },
            InheritAuth = true,
            TimeoutMs = -1,
            MaxRedirects = -1,
            EncodeUrl = false,
            FollowRedirects = false,
        });

        Assert.Equal(
            "meta {\n  name: Purge\n  type: http\n  seq: 2\n}\n\n"
            + "http {\n  method: purge\n  url: \n  body: json\n  auth: inherit\n}\n\n"
            + "headers {\n  \"say \\\"hi\\\"\": a: b {c}\n  X-Multi: '''\n    one\n    two\n  '''\n  X-Empty: \n  ~X-Off: no\n}\n\n"
            + "body:json {\n  {\n    \"a\": 1\n  }\n  \n}\n\n"
            + "settings {\n  encodeUrl: false\n  timeout: 0\n  followRedirects: false\n  maxRedirects: 5\n}\n",
            written);
        var (back, error) = BruReader.ReadRequest("purge.bru", written);
        Assert.Null(error);
        Assert.Equal("PURGE", back!.Method);
        Assert.Equal([new("say \"hi\"", "a: b {c}", true), new("X-Multi", "one\ntwo", true), new("X-Empty", "", true), new("X-Off", "no", false)], back.Headers);
        Assert.Equal("{\n  \"a\": 1\n}\n", back.Body.Data);
        Assert.True(back.Auth.IsInherit);
    }

    /// <summary>
    /// <c>fixtures/bruno/bru-saved</c>: the shapes <c>fixtures/bruno/saved</c> holds for YAML, as INU
    /// writes them into a <c>.bru</c> collection, for the maintainer to open and save in Bruno. The
    /// two bodies with CR LF line breaks are under <c>data/</c>, as a <c>.bru</c> text block can't keep them.
    /// </summary>
    public static IReadOnlyList<(string File, NewHttpRequest Request)> SavedFixture { get; } =
    [
        .. OpenCollectionWriterTests.SavedFixture.Select(s => (Path.ChangeExtension(s.File, ".bru"), s.Request switch
        {
            { Name: "GET with a body" } r => r with { Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("data/GET with a body.txt", "text/plain", true)] } },
            { Name: "Control characters" } r => r with { Body = new CollectionBody(CollectionBodyKind.File) { Files = [new("data/Control characters.txt", "text/plain", true)] } },
            var r => r,
        })),
    ];

    [Fact]
    public void The_bru_saved_fixture_collection_is_what_INU_writes_for_its_requests()
    {
        var directory = Path.Combine(OpenCollectionTests.Fixtures, "bru-saved");
        Assert.Equal(
            SavedFixture.Select(s => s.File).Append("bruno.json").Order(StringComparer.Ordinal),
            Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach (var (file, request) in SavedFixture)
        {
            Assert.Equal(File.ReadAllText(Path.Combine(directory, file)), BruWriter.HttpRequest(request));
        }
    }

    [Fact]
    public async Task Every_bru_file_written_reads_back_as_the_request_it_was_written_from()
    {
        var collection = await OpenAsync(Path.Combine(OpenCollectionTests.Fixtures, "bru-saved"));
        Assert.Empty(collection.BrokenFiles);
        var read = collection.Root.Items.OfType<CollectionRequest>().ToDictionary(r => Path.GetFileName(r.Path));
        Assert.Equal(SavedFixture.Count, read.Count);
        foreach (var (file, request) in SavedFixture)
        {
            var back = read[file];
            Assert.Equal(request.Name, back.Name);
            Assert.Equal(request.Seq, back.Seq);
            Assert.Equal(request.Method, back.Method);
            Assert.Equal(request.Url, back.Url);
            Assert.Equal(request.Headers, back.Headers);
            Assert.Equal(request.Body.Kind, back.Body.Kind);
            Assert.Equal(request.Body.Data, back.Body.Data);
            Assert.Equal(request.Body.Fields, back.Body.Fields);
            Assert.Equal(request.Body.Files, back.Body.Files);
            Assert.Equal(new CollectionRequestSettings(request.FollowRedirects, request.MaxRedirects, request.TimeoutMs == 0 ? null : request.TimeoutMs), back.Settings);
            Assert.Equal(request.OmitHeaders, back.OmitHeaders);
            Assert.Equal(CollectionAuth.None, back.Auth);
            Assert.Empty(back.File.UnknownBlocks);
        }
    }

    // ---- Create, rename, and move ----

    public static async Task<TheoryData<string, string>> EveryBruFixtureRequest()
    {
        var data = new TheoryData<string, string>();
        foreach (var collection in new[] { "bru-orders-api", "bru-hand-edited", "bru-saved" })
        {
            var root = Path.Combine(OpenCollectionTests.Fixtures, collection);
            var tree = (await CollectionFormats.OpenAsync(root, Disk, CancellationToken.None)).Collection!;
            foreach (var request in All(tree.Root).OfType<CollectionRequest>())
            {
                data.Add(collection, Relative(root, request.Path));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryBruFixtureRequest))]
    public async Task Renaming_any_bru_fixture_request_changes_only_its_name_and_renaming_it_back_restores_the_file_byte_for_byte(string fixture, string file)
    {
        var (root, _, request) = await OpenRequestAsync(fixture, file);
        var before = Snapshot(root);
        const string Renamed = "Renamed: {柴犬}, it's \"v2\"";

        var result = await CollectionEditor.RenameRequestAsync(request, Renamed, Path.GetFileNameWithoutExtension(file), Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        AssertOnlyChanged(before, Snapshot(root), file);
        var reread = CollectionEditorTests.Request(await OpenAsync(root), file);
        Assert.Equal(Renamed, reread.Name);
        Assert.Equal(CollectionRequestContent.Of(request), CollectionRequestContent.Of(reread));
        Assert.Equal(request.Seq, reread.Seq);
        Assert.Equal(request.File.UnknownBlocks.Select(u => u.Text), reread.File.UnknownBlocks.Select(u => u.Text));

        var back = await CollectionEditor.RenameRequestAsync(reread, request.Name, Path.GetFileNameWithoutExtension(file), Disk, Token);
        Assert.True(back.Succeeded, back.Error);
        Assert.Equal(before[file], await File.ReadAllBytesAsync(Path.Join(root, file), Token));
    }

    [Fact]
    public async Task A_new_bru_request_is_the_file_Bruno_makes_last_in_its_folder_with_its_auth_inherited()
    {
        var root = CopyFixture("bru-orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.CreateRequestAsync(collection, FolderOf(collection, "users"), "List users: all", "List users.bru", "GET", "{{baseUrl}}/users?page=1", Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.Join(root, "users", "List users.bru"), result.FilePath);
        AssertOnlyChanged(before, Snapshot(root), "users/List users.bru");
        Assert.Equal(
            "meta {\n  name: List users: all\n  type: http\n  seq: 4\n}\n\nget {\n  url: {{baseUrl}}/users?page=1\n  body: none\n  auth: inherit\n}\n\n"
            + "settings {\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n}\n",
            await File.ReadAllTextAsync(result.FilePath!, Token));
        var created = CollectionEditorTests.Request(await OpenAsync(root), "users/List users.bru");
        Assert.Equal("List users: all", created.Name);
        Assert.True(created.Auth.IsInherit);
        Assert.Equal("List users: all", FolderOf(await OpenAsync(root), "users").Items[^1].Name);
    }

    [Fact]
    public async Task A_bru_name_with_spaces_at_its_ends_or_a_reserved_file_name_is_refused_and_nothing_changes()
    {
        var root = CopyFixture("bru-orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var users = FolderOf(collection, "users");

        var spaced = await CollectionEditor.CreateRequestAsync(collection, users, " Padded", "padded", "GET", "", Disk, Token);
        var folder = await CollectionEditor.CreateRequestAsync(collection, users, "Folder", "folder", "GET", "", Disk, Token);
        var renamed = await CollectionEditor.RenameRequestAsync(CollectionEditorTests.Request(collection, "health.bru"), "Health ", "health", Disk, Token);
        var collectionFile = await CollectionEditor.RenameRequestAsync(CollectionEditorTests.Request(collection, "health.bru"), "Health", "collection", Disk, Token);

        Assert.Equal("a .bru file can't keep spaces at the start or end of a request's name: Bruno trims them. Take them out.", spaced.Error);
        Assert.Equal("a request can't be called 'folder': Bruno reads folder.bru as the folder's or collection's own settings. Choose another name.", folder.Error);
        Assert.Equal(spaced.Error, renamed.Error);
        Assert.Equal("a request can't be called 'collection': Bruno reads collection.bru as the folder's or collection's own settings. Choose another name.", collectionFile.Error);
        AssertOnlyChanged(before, Snapshot(root));
    }

    [Fact]
    public async Task A_moved_bru_request_goes_last_in_its_new_folder_with_only_its_seq_changed()
    {
        var root = CopyFixture("bru-orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.MoveRequestAsync(collection, CollectionEditorTests.Request(collection, "health.bru"), FolderOf(collection, "users"), Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        var after = Snapshot(root);
        AssertOnlyChanged(before, after, "health.bru", "users/health.bru");
        Assert.Equal(
            Encoding.UTF8.GetString(before["health.bru"]).Replace("  seq: 1\n", "  seq: 4\n", StringComparison.Ordinal),
            Encoding.UTF8.GetString(after["users/health.bru"]));
        Assert.Equal(["Get user", "Create user", "Delete user", "Health"], FolderOf(await OpenAsync(root), "users").Items.Select(i => i.Name));
    }

    public static TheoryData<string, string, string> WithoutSeqOrMeta => new()
    {
        { "no seq", "meta {\n  name: No seq\n  type: http\n}\n\nget {\n  url: http://x/a\n}\n", "meta {\n  name: No seq\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://x/a\n}\n" },
        { "no seq or type, CRLF", "meta {\r\n  name: No seq\r\n}\r\n\r\nget {\r\n  url: http://x/a\r\n}\r\n", "meta {\r\n  name: No seq\r\n  seq: 1\r\n}\r\n\r\nget {\r\n  url: http://x/a\r\n}\r\n" },
        { "an empty meta", "meta {\n}\n\nget {\n  url: http://x/a\n}\n", "meta {\n  seq: 1\n}\n\nget {\n  url: http://x/a\n}\n" },
        { "no meta", "get {\n  url: http://x/a\n}\n", "meta {\n  seq: 1\n}\n\nget {\n  url: http://x/a\n}\n" },
        { "a pair on the brace's line", "meta {  name: No seq\n  type: http\n}\n\nget {\n  url: http://x/a\n}\n", "meta {  name: No seq\n  type: http\n  seq: 1\n}\n\nget {\n  url: http://x/a\n}\n" },
    };

    [Theory]
    [MemberData(nameof(WithoutSeqOrMeta))]
    public async Task Moving_a_bru_request_without_a_seq_adds_one_where_Bruno_writes_it_in_the_file_s_own_line_endings(string what, string text, string expected)
    {
        var (root, collection) = await CollectionAsync(("no-seq.bru", text), ("empty/folder.bru", "meta {\n  name: Empty\n}\n"));

        var result = await CollectionEditor.MoveRequestAsync(collection, CollectionEditorTests.Request(collection, "no-seq.bru"), FolderOf(collection, "empty"), Disk, Token);

        Assert.True(result.Succeeded, $"{what}: {result.Error}");
        Assert.Equal(expected, await File.ReadAllTextAsync(Path.Join(root, "empty", "no-seq.bru"), Token));
    }

    // ---- Save ----

    /// <summary>Every change a tab can make short of changing the body's type, as <see cref="CollectionSaveTests"/> makes them to YAML.</summary>
    private static CollectionRequestContent EditEverything(CollectionRequestContent content) => content with
    {
        Method = content.Method == "PUT" ? "PATCH" : "PUT",
        Url = content.Url + "/edited?page=2",
        // " edited" after an empty value would start it with a space, which a .bru file can't keep.
        Headers = [.. content.Headers.Select((h, i) => i == 0 ? h with { Value = (h.Value + " edited").TrimStart(), Enabled = !h.Enabled } : h), new CollectionHeader("X-Added", "it's: new", true)],
        Params = [.. content.Params, new CollectionParam("page", "2", CollectionParamKind.Query, true), new CollectionParam("off", "", CollectionParamKind.Query, false)],
        Body = content.Body.Kind switch
        {
            CollectionBodyKind.Json or CollectionBodyKind.Text or CollectionBodyKind.Xml or CollectionBodyKind.Sparql => content.Body with { Data = content.Body.Data + "\nline two" },
            CollectionBodyKind.FormUrlEncoded => content.Body with { Fields = [.. content.Body.Fields.Skip(1), new CollectionFormField("added", "a & b", false)] },
            CollectionBodyKind.GraphQL => content.Body with { GraphQLQuery = content.Body.GraphQLQuery + " # edited", GraphQLVariables = "{\"first\": 2}" },
            _ => content.Body,
        },
        Settings = content.Settings with { TimeoutMs = 2500, FollowRedirects = !content.Settings.FollowRedirects },
    };

    [Theory]
    [MemberData(nameof(EveryBruFixtureRequest))]
    public async Task Every_edit_to_a_bru_fixture_request_reads_back_as_saved_and_saving_the_original_back_restores_what_it_held(string fixture, string file)
    {
        var (root, _, request) = await OpenRequestAsync(fixture, file);
        if (request.Kind is CollectionRequestKind.Grpc or CollectionRequestKind.WebSocket)
        {
            return;
        }

        var original = await File.ReadAllBytesAsync(request.Path, Token);
        var before = Snapshot(root);
        var opened = CollectionRequestContent.Of(request);
        var edited = CollectionEditor.AsSaved(request, EditEverything(opened));

        await SaveAsync(request, edited);
        var saved = CollectionEditorTests.Request(await OpenAsync(root), file);
        Assert.Equal(edited, CollectionRequestContent.Of(saved));
        Assert.Equal(request.Name, saved.Name);
        Assert.Equal(request.Seq, saved.Seq);
        Assert.Equal(request.Auth, saved.Auth);
        Assert.Equal(request.Docs, saved.Docs);
        Assert.Equal((request.HasScripts, request.HasVariables, request.HasAssertions), (saved.HasScripts, saved.HasVariables, saved.HasAssertions));
        Assert.Equal(request.OmitHeaders, saved.OmitHeaders);
        // Their text, not their path: a name in the method block is under the method's name (get.retry, put.retry).
        Assert.Equal(request.File.UnknownBlocks.Select(u => u.Text), saved.File.UnknownBlocks.Select(u => u.Text));
        AssertOnlyChanged(before, Snapshot(root), file);
        var bytes = await File.ReadAllBytesAsync(request.Path, Token);
        Assert.Equal(original.AsSpan().StartsWith(Encoding.UTF8.Preamble), bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        var text = saved.File.Source;
        Assert.Equal(request.File.Source.Contains("\r\n", StringComparison.Ordinal), text.Contains("\r\n", StringComparison.Ordinal));
        Assert.Equal(request.File.Source.Contains("\r\n", StringComparison.Ordinal), !text.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n', StringComparison.Ordinal));

        await SaveAsync(saved, opened);
        var restored = CollectionEditorTests.Request(await OpenAsync(root), file);
        Assert.Equal(opened, CollectionRequestContent.Of(restored));
        if (fixture != "bru-hand-edited")
        {
            // A file Bruno wrote (or INU, as Bruno writes it) comes back byte for byte.
            Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
        }
    }

    [Fact]
    public async Task Changing_the_URL_changes_only_the_URL_s_value_and_every_other_byte_stays()
    {
        var (_, _, request) = await OpenRequestAsync("bru-hand-edited", "quoting.bru");
        var original = request.File.Source;

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Url = "http://localhost:8080/items/{{id}}" });

        Assert.Equal(original.Replace("url: http://localhost:8080/echo?q=a%20b", "url: http://localhost:8080/items/{{id}}", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task A_changed_row_keeps_its_annotation_and_rows_added_and_removed_change_only_their_own_lines()
    {
        var (_, _, request) = await OpenRequestAsync("bru-hand-edited", "quoting.bru");
        var original = request.File.Source;
        var content = CollectionRequestContent.Of(request);
        var headers = content.Headers.ToList();
        var multi = headers.FindIndex(h => h.Name == "X-Multi");
        var id = headers.FindIndex(h => h.Name == "X-Request-Id");
        headers[id] = headers[id] with { Value = "replaced" };
        headers.RemoveAt(multi);
        headers.Insert(0, new CollectionHeader("X-First", "1", true));

        var text = await SaveAsync(request, content with { Headers = headers });

        Assert.Equal(
            original
                .Replace("headers {\n  \"X-Weird: key\"", "headers {\n  X-First: 1\n  \"X-Weird: key\"", StringComparison.Ordinal)
                .Replace("  @description('the request id')\n  X-Request-Id:    padded value   \n", "  @description('the request id')\n  X-Request-Id: replaced\n", StringComparison.Ordinal)
                .Replace("  X-Multi: '''\n    first line\n    second line\n  '''\n", "", StringComparison.Ordinal),
            text);
    }

    [Fact]
    public async Task Removing_every_header_takes_the_block_out_and_adding_one_puts_a_block_where_Bruno_writes_it()
    {
        var (root, collection) = await CollectionAsync(("r.bru", "meta {\n  name: R\n  type: http\n  seq: 1\n}\n\npost {\n  url: http://x\n  body: json\n  auth: none\n}\n\nheaders {\n  X-A: 1\n}\n\nbody:json {\n  {}\n}\n"));
        var request = CollectionEditorTests.Request(collection, "r.bru");

        var removed = await SaveAsync(request, CollectionRequestContent.Of(request) with { Headers = [] });
        Assert.Equal("meta {\n  name: R\n  type: http\n  seq: 1\n}\n\npost {\n  url: http://x\n  body: json\n  auth: none\n}\n\nbody:json {\n  {}\n}\n", removed);

        request = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        var added = await SaveAsync(request, CollectionRequestContent.Of(request) with
        {
            Headers = [new("X-B", "2", true)],
            Params = [new("q", "1", CollectionParamKind.Query, true)],
            Url = "http://x?q=1",
        });
        Assert.Equal(
            "meta {\n  name: R\n  type: http\n  seq: 1\n}\n\npost {\n  url: http://x?q=1\n  body: json\n  auth: none\n}\n\nparams:query {\n  q: 1\n}\n\nheaders {\n  X-B: 2\n}\n\nbody:json {\n  {}\n}\n",
            added);
    }

    [Fact]
    public async Task A_new_body_type_sets_the_mode_and_adds_its_block_in_Bruno_s_order_keeping_the_old_one_as_Bruno_does()
    {
        var (root, collection) = await CollectionAsync(("r.bru", "meta {\n  name: R\n}\n\npost {\n  url: http://x\n  body: json\n}\n\nbody:json {\n  {\"a\": 1}\n}\n\nsettings {\n  encodeUrl: true\n}\n"));
        var request = CollectionEditorTests.Request(collection, "r.bru");

        var form = await SaveAsync(request, CollectionRequestContent.Of(request) with
        {
            Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [new("a", "1", true), new("b c", "2", false)] },
        });
        Assert.Equal(
            "meta {\n  name: R\n}\n\npost {\n  url: http://x\n  body: formUrlEncoded\n}\n\nbody:json {\n  {\"a\": 1}\n}\n\nbody:form-urlencoded {\n  a: 1\n  ~\"b c\": 2\n}\n\nsettings {\n  encodeUrl: true\n}\n",
            form);

        request = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        var none = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = CollectionBody.None });
        Assert.Equal(form.Replace("body: formUrlEncoded", "body: none", StringComparison.Ordinal), none);

        // Back to JSON: Bruno's kept block is the body again, its text as it was.
        request = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        var json = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{\"a\": 1}" } });
        Assert.Equal(form.Replace("body: formUrlEncoded", "body: json", StringComparison.Ordinal), json);
    }

    [Fact]
    public async Task A_body_without_a_mode_gets_one_after_the_URL_and_empty_text_takes_its_block_out()
    {
        var (root, collection) = await CollectionAsync(("r.bru", "get {\n  url: http://x\n}\n"));
        var request = CollectionEditorTests.Request(collection, "r.bru");

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = new CollectionBody(CollectionBodyKind.Text) { Data = "hello\n" } });
        Assert.Equal("get {\n  url: http://x\n  body: text\n}\n\nbody:text {\n  hello\n  \n}\n", text);

        request = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        Assert.Equal("hello\n", request.Body.Data);
        var empty = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = new CollectionBody(CollectionBodyKind.Text) });
        Assert.Equal("get {\n  url: http://x\n  body: text\n}\n", empty);
    }

    [Fact]
    public async Task A_GraphQL_query_and_its_variables_are_replaced_block_by_block()
    {
        var (_, _, request) = await OpenRequestAsync("bru-orders-api", "graphql/me.bru");
        var original = request.File.Source;

        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with
        {
            Body = request.Body with { GraphQLQuery = "query { me { id } }" },
        });

        var start = original.IndexOf("body:graphql {", StringComparison.Ordinal);
        var end = original.IndexOf("}\n\nbody:graphql:vars", StringComparison.Ordinal) + 1;
        Assert.Equal(original[..start] + "body:graphql {\n  query { me { id } }\n}" + original[end..], text);
    }

    [Fact]
    public async Task Settings_are_set_in_the_last_settings_block_and_a_file_without_one_gets_one_with_only_what_changed()
    {
        var (root, collection) = await CollectionAsync(
            ("with.bru", "get {\n  url: http://x\n}\n\nsettings {\n  encodeUrl: true\n  timeout: 0\n  maxRedirects: 3\n}\n"),
            ("without.bru", "get {\n  url: http://x\n}\n\ndocs {\n  About it.\n}\n"));

        var with = CollectionEditorTests.Request(collection, "with.bru");
        Assert.Equal(
            "get {\n  url: http://x\n}\n\nsettings {\n  encodeUrl: true\n  timeout: 1500\n  followRedirects: false\n}\n",
            await SaveAsync(with, CollectionRequestContent.Of(with) with { Settings = new CollectionRequestSettings(false, null, 1500) }));

        var without = CollectionEditorTests.Request(collection, "without.bru");
        Assert.Equal(
            "get {\n  url: http://x\n}\n\nsettings {\n  timeout: 1500\n  maxRedirects: 2\n}\n\ndocs {\n  About it.\n}\n",
            await SaveAsync(without, CollectionRequestContent.Of(without) with { Settings = new CollectionRequestSettings(true, 2, 1500) }));
        Assert.Equal(new CollectionRequestSettings(true, 2, 1500), CollectionEditorTests.Request(await OpenAsync(root), "without.bru").Settings);
    }

    [Fact]
    public async Task A_method_Bruno_has_no_block_for_turns_the_block_into_http_and_back_only_its_value_changes()
    {
        var (root, collection) = await CollectionAsync(("r.bru", "get {\n  url: http://x\n  body: none\n}\n"));
        var request = CollectionEditorTests.Request(collection, "r.bru");

        var purge = await SaveAsync(request, CollectionRequestContent.Of(request) with { Method = "PURGE" });
        Assert.Equal("http {\n  method: purge\n  url: http://x\n  body: none\n}\n", purge);

        request = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        Assert.Equal("PURGE", request.Method);
        var get = await SaveAsync(request, CollectionRequestContent.Of(request) with { Method = "GET" });
        Assert.Equal("http {\n  method: get\n  url: http://x\n  body: none\n}\n", get);
        Assert.Equal("GET", CollectionEditorTests.Request(await OpenAsync(root), "r.bru").Method);
    }

    [Fact]
    public async Task Query_and_path_parameters_in_any_order_are_saved_each_in_its_block_and_then_nothing_is_left_to_save()
    {
        var (root, collection) = await CollectionAsync(("r.bru", "get {\n  url: http://x/:id\n}\n\nparams:path {\n  id: 1\n}\n"));
        var request = CollectionEditorTests.Request(collection, "r.bru");
        var tab = CollectionRequestContent.Of(request) with
        {
            Url = "http://x/:id?a=1",
            Params = [new("a", "1", CollectionParamKind.Query, true), new("id", "1", CollectionParamKind.Path, true), new("off", "", CollectionParamKind.Query, false)],
        };

        var text = await SaveAsync(request, tab);

        Assert.Equal("get {\n  url: http://x/:id?a=1\n}\n\nparams:query {\n  a: 1\n  ~off: \n}\n\nparams:path {\n  id: 1\n}\n", text);
        var saved = CollectionEditorTests.Request(await OpenAsync(root), "r.bru");
        Assert.Equal(CollectionRequestContent.Of(saved), CollectionEditor.AsSaved(saved, tab));
        Assert.NotEqual(CollectionRequestContent.Of(saved), tab);
    }

    public static TheoryData<string, string> CannotHold => new()
    {
        { "method", "a .bru file keeps the method in one case: Bruno writes it in lower case and sends it in upper case, so 'Purge' can't be saved as typed. Use PURGE." },
        { "url", "a .bru file can't keep spaces at the start or end of the URL: Bruno trims them. Take them out." },
        { "header value", "a .bru file can't keep spaces at the start or end of the value of the header 'X-Pad': Bruno trims them. Take them out." },
        { "header name", "a .bru file can't hold the header '~X': Bruno reads a name that starts with ~ as switched off." },
        { "form value", "a .bru file can't keep spaces at the start or end of the value of the form field 'f': Bruno trims them. Take them out." },
        { "crlf body", "a .bru file keeps the body's line breaks as LF only, so Bruno would send its CR LF ones as LF. Change them to LF, or keep this request in a YAML collection." },
    };

    [Theory]
    [MemberData(nameof(CannotHold))]
    public async Task What_a_bru_file_can_t_hold_is_refused_by_name_and_the_file_stays_as_it_was(string what, string because)
    {
        var (_, _, request) = await OpenRequestAsync("bru-orders-api", "users/create-user.bru");
        var original = await File.ReadAllBytesAsync(request.Path, Token);
        var content = CollectionRequestContent.Of(request);
        content = what switch
        {
            "method" => content with { Method = "Purge" },
            "url" => content with { Url = content.Url + " " },
            "header value" => content with { Headers = [.. content.Headers, new("X-Pad", " padded", true)] },
            "header name" => content with { Headers = [.. content.Headers, new("~X", "1", true)] },
            "form value" => content with { Body = new CollectionBody(CollectionBodyKind.FormUrlEncoded) { Fields = [new("f", "trailing ", true)] } },
            _ => content with { Body = content.Body with { Data = "{\r\n}" } },
        };

        var result = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);

        Assert.Equal(because, result.Error);
        Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
    }

    [Fact]
    public async Task A_file_changed_on_disk_since_it_was_read_is_never_overwritten()
    {
        var (_, _, request) = await OpenRequestAsync("bru-orders-api", "health.bru");
        await File.WriteAllTextAsync(request.Path, request.File.Source.Replace("Health", "Changed elsewhere", StringComparison.Ordinal), Token);

        var result = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request) with { Url = "http://x" }, Disk, Token);

        Assert.Equal("health.bru has changed on disk since INU read it, so INU left it alone.", result.Error);
        Assert.Contains("Changed elsewhere", await File.ReadAllTextAsync(request.Path, Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_the_type_of_a_body_in_Bruno_s_old_untyped_block_is_refused_and_its_text_can_still_be_saved()
    {
        var (_, _, request) = await OpenRequestAsync("bru-hand-edited", "legacy.bru");
        var original = await File.ReadAllBytesAsync(request.Path, Token);

        var refused = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request) with { Body = new CollectionBody(CollectionBodyKind.Text) { Data = "x" } }, Disk, Token);

        Assert.Equal("legacy.bru couldn't be saved: it has Bruno's old untyped body { … } block, which makes the body JSON whatever its type says. Open and save it in Bruno once, which writes it as body:json, then change its type here.", refused.Error);
        Assert.Equal(original, await File.ReadAllBytesAsync(request.Path, Token));
        var text = await SaveAsync(request, CollectionRequestContent.Of(request) with { Body = request.Body with { Data = "{\"legacy\": false}" } });
        Assert.Contains("body {\n  {\"legacy\": false}\n}", text, StringComparison.Ordinal);
    }

    // ---- Saving a history entry ----

    /// <summary>An entry as <c>inu send</c> sends it: curl's leading headers, then <paramref name="headers"/>, then the body's length.</summary>
    private static async Task<Inu.Core.History.HistoryEntry> EntryAsync(string method, string url, byte[] body, params HttpHeader[] headers)
    {
        var store = Store(NewDirectory());
        var host = new Uri(url).Authority;
        HttpHeader[] sent =
        [
            new("Host", host), new("User-Agent", RequestDefaults.UserAgent), new("Accept", "*/*"), .. headers,
            .. body.Length > 0 ? [new HttpHeader("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))] : Array.Empty<HttpHeader>(),
        ];
        var id = await store.SaveAsync(Record(url, method, requestBody: body, headers: sent));
        return await store.GetAsync(id);
    }

    private static async Task<PreparedRequest> PrepareAsync(string root, string relative)
    {
        var collection = await OpenAsync(root);
        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, CollectionEditorTests.Request(collection, relative), Disk, Token);
        return Assert.IsType<PreparedRequest>(prepared.Request);
    }

    [Fact]
    public async Task A_history_entry_saved_into_a_bru_collection_is_a_bru_file_that_sends_what_was_sent_with_secrets_as_variables()
    {
        var (root, _) = await CollectionAsync(("api/folder.bru", "meta {\n  name: API\n}\n"));
        var body = Encoding.UTF8.GetBytes("{\"name\":\"柴犬\"}");
        var entry = await EntryAsync(
            "POST", "http://api.test/users?notify=true", body,
            new HttpHeader("Authorization", "Bearer s3cret"), new HttpHeader("x-dup", "1"), new HttpHeader("X-DUP", "2"), new HttpHeader("Content-Type", "application/json"));

        var saved = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Create user.bru", Disk, Token);

        Assert.True(saved.Saved, saved.Error);
        Assert.Equal(Path.Join(root, "api", "Create user.bru"), saved.FilePath);
        Assert.Equal(["Authorization is saved as {{authorization}}, not its value. Set authorization in an environment to send it."], saved.Notes);
        var text = await File.ReadAllTextAsync(saved.FilePath!, Token);
        Assert.Equal(
            "meta {\n  name: Create user\n  type: http\n  seq: 1\n}\n\npost {\n  url: http://api.test/users?notify=true\n  body: json\n  auth: none\n}\n\n"
            + "headers {\n  Authorization: {{authorization}}\n  x-dup: 1\n  X-DUP: 2\n  Content-Type: application/json\n}\n\nbody:json {\n  {\"name\":\"柴犬\"}\n}\n\n"
            + "settings {\n  encodeUrl: false\n  timeout: 0\n  followRedirects: false\n  maxRedirects: 50\n}\n",
            text);
        Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
        var prepared = await PrepareAsync(root, "api/Create user.bru");
        Assert.Equal(body, prepared.Body.ToArray());
        Assert.Equal(entry.Request.Url, prepared.Url);
    }

    [Fact]
    public async Task A_text_body_a_bru_file_can_t_keep_goes_under_data_and_a_form_it_can_t_keep_is_saved_as_text()
    {
        var (root, _) = await CollectionAsync(("api/folder.bru", "meta {\n  name: API\n}\n"));
        var crlf = Encoding.UTF8.GetBytes("line one\r\nline two\r\n");
        var form = Encoding.UTF8.GetBytes("name=trailing+&b=1");
        var crlfEntry = await EntryAsync("POST", "http://api.test/notes", crlf, new HttpHeader("Content-Type", "text/plain"));
        var formEntry = await EntryAsync("POST", "http://api.test/login", form, new HttpHeader("Content-Type", "application/x-www-form-urlencoded"));

        var notes = await CollectionSaver.SaveHistoryEntryAsync(crlfEntry, Path.Join(root, "api"), "Notes", Disk, Token);
        var login = await CollectionSaver.SaveHistoryEntryAsync(formEntry, Path.Join(root, "api"), "Log in", Disk, Token);

        Assert.True(notes.Saved, notes.Error);
        Assert.Equal(["Its body is text a .bru file can't keep exactly (its CR line breaks would be LF), so its 20 bytes are saved as data/Notes.txt, from the collection's root, and the request sends that file."], notes.Notes);
        Assert.Equal(crlf, await File.ReadAllBytesAsync(Path.Join(root, "data", "Notes.txt"), Token));
        Assert.Contains("body:file {\n  file: @file(data/Notes.txt) @contentType(text/plain)\n}", await File.ReadAllTextAsync(notes.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(crlf, (await PrepareAsync(root, "api/Notes.bru")).Body.ToArray());

        Assert.True(login.Saved, login.Error);
        Assert.Contains("body:text {\n  name=trailing+&b=1\n}", await File.ReadAllTextAsync(login.FilePath!, Token), StringComparison.Ordinal);
        Assert.Equal(form, (await PrepareAsync(root, "api/Log in.bru")).Body.ToArray());
    }

    [Fact]
    public async Task Saving_into_a_bru_collection_refuses_its_reserved_names_and_never_replaces_a_file()
    {
        var (root, _) = await CollectionAsync(("api/folder.bru", "meta {\n  name: API\n}\n"), ("api/Taken.bru", "get {\n  url: http://x\n}\n"));
        var entry = await EntryAsync("GET", "http://api.test/", []);
        var before = Snapshot(root);

        var folder = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "folder", Disk, Token);
        var taken = await CollectionSaver.SaveHistoryEntryAsync(entry, Path.Join(root, "api"), "Taken", Disk, Token);

        Assert.Equal("a request can't be called 'folder': Bruno reads folder.bru as the folder's or collection's own settings. Choose another name.", folder.Error);
        Assert.Equal($"{Path.Join(root, "api", "Taken.bru")} already exists, and saving never replaces a request. Choose another name.", taken.Error);
        AssertOnlyChanged(before, Snapshot(root));
    }
}
