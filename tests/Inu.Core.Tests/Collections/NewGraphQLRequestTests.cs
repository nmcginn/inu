using Inu.Core.Collections;
using Inu.Core.Collections.Bru;
using Inu.Core.Collections.OpenCollection;
using Inu.Core.Storage;
using static Inu.Core.Tests.Collections.CollectionEditorTests;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M12b: a new GraphQL request, as Bruno's New Request makes one, in YAML (filestore 0.15.0's
/// <c>stringifyGraphQLRequest</c>) and in <c>.bru</c> (its <c>stringifyRequest</c> through
/// <c>jsonToBru</c>), next to every fixture collection's own files without changing a byte of them;
/// and a query typed into it and saved, written as Bruno writes the file for that request.
/// </summary>
public sealed class NewGraphQLRequestTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private static string Fixture(params string[] path) => File.ReadAllText(Path.Combine([OpenCollectionTests.Fixtures, .. path]));

    /// <summary><c>orders-api/graphql/me.yml</c>'s request, as <see cref="NewHttpRequest"/> holds it.</summary>
    private static NewHttpRequest Me => new()
    {
        Name = "Me",
        Kind = CollectionRequestKind.GraphQL,
        Seq = 1,
        Method = "POST",
        Url = "http://localhost:8080/graphql",
        Body = new CollectionBody(CollectionBodyKind.GraphQL)
        {
            GraphQLQuery = "query Me($first: Int) {\n  me { id name orders(first: $first) { id } }\n}",
            GraphQLVariables = "{\n  // how many orders\n  \"first\": 10,\n  \"note\": \"ünïcode \\\"quoted\\\" <tag>\",\n  \"ratio\": 1.50\n}",
        },
        EncodeUrl = true,
        FollowRedirects = true,
        MaxRedirects = 5,
    };

    /// <summary>What <see cref="CollectionEditor.CreateRequestAsync(CollectionTree, CollectionFolder, CollectionRequestKind, string, string, string, string, IFileSystem, CancellationToken)"/> writes for these.</summary>
    private static NewHttpRequest Created(string name, int seq, string url, CollectionBody? body = null) => new()
    {
        Name = name,
        Kind = CollectionRequestKind.GraphQL,
        Seq = seq,
        Method = "POST",
        Url = url,
        Body = body ?? CollectionBody.None,
        EncodeUrl = true,
        FollowRedirects = true,
        MaxRedirects = 5,
        InheritAuth = true,
    };

    private static CollectionFolder FolderAt(CollectionTree collection, string relative) =>
        relative.Length == 0 ? collection.Root : All(collection.Root).OfType<CollectionFolder>().Single(f => Relative(collection.Directory, f.Path) == relative);

    // ---- The file, as Bruno writes it ----

    [Fact]
    public void A_GraphQL_request_is_written_as_Bruno_saved_the_YAML_fixture()
    {
        // orders-api was saved in Bruno with nothing changing on disk (decision 86), so me.yml is Bruno's own output.
        Assert.Equal(Fixture("orders-api", "graphql", "me.yml"), OpenCollectionWriter.HttpRequest(Me));
    }

    [Fact]
    public void A_GraphQL_request_is_written_as_jsonToBru_writes_the_bru_fixture()
    {
        Assert.Equal(Fixture("bru-orders-api", "graphql", "me.bru"), BruWriter.HttpRequest(Me));
    }

    [Fact]
    public void A_new_GraphQL_request_has_no_body_until_it_has_a_query_or_variables_and_POST_when_no_method_is_given()
    {
        var empty = Created("Me", 1, "") with { Method = "" };
        var onlyVariables = Created("Me", 1, "") with { Body = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLVariables = "{}" } };

        Assert.Equal(
            "info:\n  name: Me\n  type: graphql\n  seq: 1\n\ngraphql:\n  method: POST\n  url: \"\"\n  auth: inherit\n\n"
            + "settings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n  forwardAuthorizationHeader: true\n",
            OpenCollectionWriter.HttpRequest(empty));
        Assert.Equal(
            "meta {\n  name: Me\n  type: graphql\n  seq: 1\n}\n\npost {\n  url: \n  body: none\n  auth: inherit\n}\n\n"
            + "settings {\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n}\n",
            BruWriter.HttpRequest(empty));
        Assert.Contains("  body:\n    variables: \"{}\"\n  auth: inherit\n", OpenCollectionWriter.HttpRequest(onlyVariables), StringComparison.Ordinal);
        Assert.DoesNotContain("query:", OpenCollectionWriter.HttpRequest(onlyVariables), StringComparison.Ordinal);
        Assert.Contains("body:graphql:vars {\n  {}\n}\n", BruWriter.HttpRequest(onlyVariables), StringComparison.Ordinal);
        Assert.DoesNotContain("body:graphql {", BruWriter.HttpRequest(onlyVariables), StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_GraphQL_file_can_t_hold_is_refused_rather_than_left_out()
    {
        var json = Created("Me", 1, "") with { Body = new CollectionBody(CollectionBodyKind.Json) { Data = "{}" } };
        var omitting = Created("Me", 1, "") with { OmitHeaders = ["User-Agent"] };
        var httpWithQuery = Created("Me", 1, "") with { Kind = CollectionRequestKind.Http, Body = Me.Body };
        var grpc = Created("Me", 1, "") with { Kind = CollectionRequestKind.Grpc };

        foreach (var request in new[] { json, omitting, httpWithQuery, grpc })
        {
            Assert.Throws<ArgumentException>(() => OpenCollectionWriter.HttpRequest(request));
            Assert.Throws<ArgumentException>(() => BruWriter.HttpRequest(request));
        }
    }

    // ---- Creating one in a collection ----

    [Theory]
    [InlineData("orders-api", ".yml")]
    [InlineData("bru-orders-api", ".bru")]
    public async Task A_new_GraphQL_request_is_the_file_Bruno_makes_last_in_its_folder_and_reads_back_as_GraphQL(string fixture, string extension)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var result = await CollectionEditor.CreateRequestAsync(
            collection, FolderAt(collection, "graphql"), CollectionRequestKind.GraphQL, "Orders: mine", "Orders", "POST", "{{baseUrl}}/graphql", Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(Path.Join(root, "graphql", "Orders" + extension), result.FilePath);
        AssertOnlyChanged(before, Snapshot(root), "graphql/Orders" + extension);
        var expected = extension == ".bru"
            ? "meta {\n  name: Orders: mine\n  type: graphql\n  seq: 2\n}\n\npost {\n  url: {{baseUrl}}/graphql\n  body: none\n  auth: inherit\n}\n\n"
                + "settings {\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n}\n"
            : "info:\n  name: \"Orders: mine\"\n  type: graphql\n  seq: 2\n\ngraphql:\n  method: POST\n  url: \"{{baseUrl}}/graphql\"\n  auth: inherit\n\n"
                + "settings:\n  encodeUrl: true\n  timeout: 0\n  followRedirects: true\n  maxRedirects: 5\n  forwardAuthorizationHeader: true\n";
        Assert.Equal(expected, await File.ReadAllTextAsync(result.FilePath!, Token));

        var reread = await OpenAsync(root);
        var created = Request(reread, "graphql/Orders" + extension);
        Assert.Equal(CollectionRequestKind.GraphQL, created.Kind);
        Assert.Equal("Orders: mine", created.Name);
        Assert.Equal("POST", created.Method);
        Assert.Equal("{{baseUrl}}/graphql", created.Url);
        Assert.Equal(CollectionBodyKind.None, created.Body.Kind);
        Assert.True(created.Auth.IsInherit);
        Assert.Equal(["Me", "Orders: mine"], FolderAt(reread, "graphql").Items.Select(i => i.Name));
    }

    [Fact]
    public async Task A_GraphQL_request_keeps_the_method_chosen_for_it()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);

        var result = await CollectionEditor.CreateRequestAsync(collection, collection.Root, CollectionRequestKind.GraphQL, "Persisted", "persisted", "GET", "", Disk, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("GET", Request(await OpenAsync(root), "persisted.yml").Method);
    }

    [Fact]
    public async Task Only_HTTP_and_GraphQL_requests_are_made_and_a_refusal_writes_nothing()
    {
        var root = CopyFixture("orders-api");
        var collection = await OpenAsync(root);
        var before = Snapshot(root);

        var grpc = await CollectionEditor.CreateRequestAsync(collection, collection.Root, CollectionRequestKind.Grpc, "Stream", "stream", "POST", "", Disk, Token);
        var socket = await CollectionEditor.CreateRequestAsync(collection, collection.Root, CollectionRequestKind.WebSocket, "Ticker", "ticker-2", "GET", "", Disk, Token);
        var taken = await CollectionEditor.CreateRequestAsync(collection, FolderAt(collection, "graphql"), CollectionRequestKind.GraphQL, "Me", "ME", "POST", "", Disk, Token);

        Assert.Equal("INU makes HTTP and GraphQL requests, and doesn't send gRPC; make a gRPC request in Bruno.", grpc.Error);
        Assert.Equal("INU makes HTTP and GraphQL requests, and doesn't send WebSocket; make a WebSocket request in Bruno.", socket.Error);
        Assert.Contains("which Windows and macOS would take for the same file as ME.yml", taken.Error, StringComparison.Ordinal);
        AssertOnlyChanged(before, Snapshot(root));
    }

    public static TheoryData<string> EveryFixtureCollection() =>
        ["orders-api", "hand-edited", "saved", "oauth2-api", "bru-orders-api", "bru-hand-edited", "bru-saved"];

    /// <summary>
    /// A GraphQL request made in every folder of every fixture collection: Bruno's own, hand-edited
    /// with comments, flow style, CRLF, a byte order mark, and blocks INU doesn't read, INU's saved
    /// files, and OAuth 2.0's. Only the new files appear; every other file keeps every byte and
    /// reads as it did.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryFixtureCollection))]
    public async Task Every_fixture_collection_is_unchanged_around_a_new_GraphQL_request_in_each_of_its_folders(string fixture)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        var before = Snapshot(root);
        var requestsBefore = All(collection.Root).OfType<CollectionRequest>().ToDictionary(r => Relative(root, r.Path), CollectionRequestContent.Of);
        var folders = All(collection.Root).OfType<CollectionFolder>().Prepend(collection.Root).ToList();
        var made = new List<(string File, string Folder, int Seq)>();

        foreach (var folder in folders)
        {
            var current = FolderAt(await OpenAsync(root), Relative(root, folder.Path) is "." ? "" : Relative(root, folder.Path));
            var seq = CollectionSaver.NextSeq(current);
            var result = await CollectionEditor.CreateRequestAsync(
                await OpenAsync(root), current, CollectionRequestKind.GraphQL, "New GraphQL 犬", "new-graphql", "POST", "{{baseUrl}}/graphql", Disk, Token);
            Assert.True(result.Succeeded, $"{folder.Path}: {result.Error}");
            made.Add((Relative(root, result.FilePath!), Relative(root, folder.Path), seq));
        }

        var after = Snapshot(root);
        AssertOnlyChanged(before, after, [.. made.Select(m => m.File)]);
        var reread = await OpenAsync(root);
        foreach (var (file, folder, seq) in made)
        {
            var created = Request(reread, file);
            Assert.Equal(CollectionRequestKind.GraphQL, created.Kind);
            Assert.Same(created, FolderAt(reread, folder is "." ? "" : folder).Items.OfType<CollectionRequest>().Last());
            Assert.Equal(created.File.Source, created.Path.EndsWith(".bru", StringComparison.Ordinal)
                ? BruWriter.HttpRequest(Created("New GraphQL 犬", seq, "{{baseUrl}}/graphql"))
                : OpenCollectionWriter.HttpRequest(Created("New GraphQL 犬", seq, "{{baseUrl}}/graphql")));
        }

        foreach (var (file, content) in requestsBefore)
        {
            Assert.Equal(content, CollectionRequestContent.Of(Request(reread, file)));
        }
    }

    // ---- A query typed into it, and saved ----

    [Theory]
    [InlineData("orders-api", ".yml")]
    [InlineData("bru-orders-api", ".bru")]
    public async Task A_query_typed_into_a_new_GraphQL_request_and_saved_writes_the_file_Bruno_writes_for_it(string fixture, string extension)
    {
        var root = CopyFixture(fixture);
        var collection = await OpenAsync(root);
        var made = await CollectionEditor.CreateRequestAsync(
            collection, FolderAt(collection, "graphql"), CollectionRequestKind.GraphQL, "Orders", "orders", "POST", "{{baseUrl}}/graphql", Disk, Token);
        Assert.True(made.Succeeded, made.Error);
        var written = await File.ReadAllTextAsync(made.FilePath!, Token);
        string Expected(CollectionBody body) => extension == ".bru"
            ? BruWriter.HttpRequest(Created("Orders", 2, "{{baseUrl}}/graphql", body))
            : OpenCollectionWriter.HttpRequest(Created("Orders", 2, "{{baseUrl}}/graphql", body));

        // A query alone: no variables key or block, as Bruno leaves an empty one out.
        var query = new CollectionBody(CollectionBodyKind.GraphQL) { GraphQLQuery = "query Orders {\n  orders { id total }\n}" };
        var created = Request(await OpenAsync(root), "graphql/orders" + extension);
        var save = await CollectionEditor.SaveRequestAsync(created, CollectionRequestContent.Of(created) with { Body = query }, Disk, Token);
        Assert.True(save.Succeeded, save.Error);
        Assert.Equal(Expected(query), await File.ReadAllTextAsync(made.FilePath!, Token));

        // Then variables beside it.
        var both = query with { GraphQLVariables = "{\n  \"first\": 10\n}" };
        created = Request(await OpenAsync(root), "graphql/orders" + extension);
        save = await CollectionEditor.SaveRequestAsync(created, CollectionRequestContent.Of(created) with { Body = both }, Disk, Token);
        Assert.True(save.Succeeded, save.Error);
        Assert.Equal(Expected(both), await File.ReadAllTextAsync(made.FilePath!, Token));
        var reread = Request(await OpenAsync(root), "graphql/orders" + extension);
        Assert.Equal(both, reread.Body);
        Assert.Equal(CollectionRequestKind.GraphQL, reread.Kind);

        // And emptied again: Bruno writes no body for a query and variables that are both empty.
        save = await CollectionEditor.SaveRequestAsync(reread, CollectionRequestContent.Of(reread) with { Body = new CollectionBody(CollectionBodyKind.GraphQL) }, Disk, Token);
        Assert.True(save.Succeeded, save.Error);
        Assert.Equal(extension == ".bru" ? written.Replace("body: none", "body: graphql", StringComparison.Ordinal) : written, await File.ReadAllTextAsync(made.FilePath!, Token));
    }
}
