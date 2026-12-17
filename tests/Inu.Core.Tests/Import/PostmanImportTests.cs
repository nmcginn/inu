using System.Text;
using Inu.Core.Collections;
using Inu.Core.Import;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Core.Tests.Import;

/// <summary>
/// M13b's acceptance in Core (decision 153): a Postman v2.0 or v2.1 export becomes a new collection
/// written as Bruno's app writes an import, in YAML or <c>.bru</c>, every file byte for byte as
/// <c>fixtures/postman/expected</c> holds it (written from Bruno's converter and filestore source,
/// fixtures/postman/README.md); INU opens what it wrote with nothing broken; and everything the
/// collection doesn't hold as the export had it is in the import's report.
/// </summary>
public sealed class PostmanImportTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "postman");
    private static readonly PhysicalFileSystem Disk = new();
    private readonly string _location = Path.Combine(Path.GetTempPath(), "inu-import-" + Guid.NewGuid().ToString("N"));

    public PostmanImportTests() => Directory.CreateDirectory(_location);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_location, recursive: true);

    public static TheoryData<string, CollectionImportFormat> Exports() => new()
    {
        { "orders-api", CollectionImportFormat.Yaml },
        { "orders-api", CollectionImportFormat.Bru },
        { "reported", CollectionImportFormat.Yaml },
        { "reported", CollectionImportFormat.Bru },
    };

    private static string ExportPath(string name) => Path.Combine(Fixtures, name + ".postman_collection.json");

    private static string Expected(string name, CollectionImportFormat format) =>
        Path.Combine(Fixtures, "expected", name, format == CollectionImportFormat.Yaml ? "yml" : "bru");

    private static ImportReadResult Read(string json) => PostmanExport.Read(Encoding.UTF8.GetBytes(json));

    private static async Task<ImportReadResult> ReadFixtureAsync(string name) =>
        PostmanExport.Read(await File.ReadAllBytesAsync(ExportPath(name), Token));

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task Every_file_is_written_as_Brunos_import_writes_it(string name, CollectionImportFormat format)
    {
        var read = await ReadFixtureAsync(name);
        Assert.Null(read.Error);
        var files = CollectionImport.Files(read.Collection!, read.Collection!.Name, format);

        var expected = Expected(name, format);
        var expectedPaths = Directory.GetFiles(expected, "*", SearchOption.AllDirectories).Select(p => Relative(expected, p)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(expectedPaths, files.Select(f => f.RelativePath).Order(StringComparer.Ordinal).ToList());
        foreach (var file in files)
        {
            Assert.Equal(await File.ReadAllTextAsync(Path.Combine(expected, file.RelativePath), Token), file.Text);
        }
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task An_import_writes_a_new_folder_named_for_the_collection_with_an_empty_environments_folder(string name, CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath(name), _location, format, Disk, Token);

        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(_location, CollectionImport.FolderName(result.Collection!.Name)), result.Directory);
        var expected = Expected(name, format);
        var written = Directory.GetFiles(result.Directory!, "*", SearchOption.AllDirectories);
        Assert.Equal(
            Directory.GetFiles(expected, "*", SearchOption.AllDirectories).Select(p => Relative(expected, p)).Order(StringComparer.Ordinal),
            written.Select(p => Relative(result.Directory!, p)).Order(StringComparer.Ordinal));
        foreach (var path in written)
        {
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(expected, Relative(result.Directory!, path)), Token), await File.ReadAllBytesAsync(path, Token));
        }

        Assert.True(Directory.Exists(Path.Combine(result.Directory!, "environments")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(result.Directory!, "environments")));
        Assert.Single(Directory.GetDirectories(_location));
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task INU_opens_what_it_imported_with_every_request_and_nothing_broken(string name, CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath(name), _location, format, Disk, Token);
        var opened = await CollectionFormats.OpenAsync(result.Directory!, Disk, Token);

        Assert.True(opened.Succeeded, opened.Error);
        var collection = opened.Collection!;
        Assert.Empty(collection.BrokenFiles);
        Assert.Equal(result.Collection!.RequestCount, collection.RequestCount);
        Assert.Equal(format == CollectionImportFormat.Yaml ? ".yml" : ".bru", collection.RequestExtension);
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task Saving_an_imported_request_unchanged_or_edited_and_put_back_leaves_its_file_as_imported(string name, CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath(name), _location, format, Disk, Token);
        var collection = (await CollectionFormats.OpenAsync(result.Directory!, Disk, Token)).Collection!;
        var requests = new List<CollectionRequest>();
        void Walk(CollectionFolder folder)
        {
            requests.AddRange(folder.Items.OfType<CollectionRequest>());
            foreach (var child in folder.Items.OfType<CollectionFolder>())
            {
                Walk(child);
            }
        }

        Walk(collection.Root);
        Assert.Equal(result.Collection!.RequestCount, requests.Count);
        foreach (var request in requests)
        {
            var imported = await File.ReadAllTextAsync(request.Path, Token);
            var content = CollectionRequestContent.Of(request);
            var saved = await CollectionEditor.SaveRequestAsync(request, content, Disk, Token);
            Assert.True(saved.Succeeded, $"{request.Name}: {saved.Error}");
            Assert.Equal(imported, await File.ReadAllTextAsync(request.Path, Token));

            // An edit, then the edit taken back, as a tab saves twice.
            var reread = (await CollectionFormats.OpenAsync(result.Directory!, Disk, Token)).Collection!;
            var again = Find(reread.Root, request.Path);
            var edited = await CollectionEditor.SaveRequestAsync(again, content with { Url = content.Url + "/edited" }, Disk, Token);
            Assert.True(edited.Succeeded, $"{request.Name}: {edited.Error}");
            var back = Find((await CollectionFormats.OpenAsync(result.Directory!, Disk, Token)).Collection!.Root, request.Path);
            var restored = await CollectionEditor.SaveRequestAsync(back, content, Disk, Token);
            Assert.True(restored.Succeeded, $"{request.Name}: {restored.Error}");
            Assert.Equal(imported, await File.ReadAllTextAsync(request.Path, Token));
        }

        static CollectionRequest Find(CollectionFolder folder, string path) =>
            folder.Items.OfType<CollectionRequest>().FirstOrDefault(r => r.Path == path)
            ?? folder.Items.OfType<CollectionFolder>().Select(f => Find(f, path)).First(r => r is not null);
    }

    [Theory]
    [InlineData(CollectionImportFormat.Yaml)]
    [InlineData(CollectionImportFormat.Bru)]
    public async Task An_imported_request_reads_back_as_the_export_had_it(CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, format, Disk, Token);
        var collection = (await CollectionFormats.OpenAsync(result.Directory!, Disk, Token)).Collection!;
        var users = collection.Root.Items.OfType<CollectionFolder>().Single(f => f.Name == "Users");
        var get = users.Items.OfType<CollectionRequest>().Single(r => r.Name == "Get user");

        Assert.Equal("GET", get.Method.ToUpperInvariant());
        Assert.Equal("{{baseUrl}}/users/:id?include=orders&page=2", get.Url);

        // Order, case, duplicates, and the one that's off, as the export had them.
        Assert.Equal(
            [
                new CollectionHeader("Accept", "application/json", true),
                new CollectionHeader("X-Trace-ID", "{{traceId}}", true),
                new CollectionHeader("x-forwarded-for", "10.0.0.1", true),
                new CollectionHeader("x-forwarded-for", "10.0.0.2", true),
                new CollectionHeader("X-Debug", "1", false),
            ],
            get.Headers);
        Assert.Equal(
            [
                new CollectionParam("include", "orders", CollectionParamKind.Query, true),
                new CollectionParam("page", "2", CollectionParamKind.Query, true),
                new CollectionParam("verbose", "true", CollectionParamKind.Query, false),
                new CollectionParam("id", "42", CollectionParamKind.Path, true),
            ],
            get.Params);
        Assert.Equal("inherit", get.Auth.Mode);
        Assert.Equal("Fetches one user.\n\n- 404 when there's no such user.", get.Docs);

        // Prepared with the collection's variables and the folder's Basic auth, it goes where the export said.
        var prepared = await CollectionRequestPreparer.PrepareAsync(collection, get, Disk, Token);
        Assert.Null(prepared.Error);
        Assert.Equal("http://localhost:8080/users/42?include=orders&page=2", prepared.Request!.Url);
        Assert.Equal(
            ["Accept", "X-Trace-ID", "x-forwarded-for", "x-forwarded-for"],
            prepared.Request.Headers.Where(h => h.Enabled && h.Role == PreparedHeaderRole.Written && h.Name != "Authorization").Select(h => h.Name));
        Assert.Contains(prepared.Request.Headers, h => h.Name == "Authorization" && h.Value.StartsWith("Basic ", StringComparison.Ordinal));

        var create = users.Items.OfType<CollectionRequest>().Single(r => r.Name == "Create user");
        Assert.Equal(CollectionBodyKind.Json, create.Body.Kind);
        Assert.Equal("{\n    \"name\": \"Ada\",\n    \"email\": \"ada@example.com\"\n}", create.Body.Data);

        var search = collection.Root.Items.OfType<CollectionRequest>().Single(r => r.Name == "Search: orders by customer/region");
        Assert.Equal("GET", search.Method.ToUpperInvariant());
        Assert.Equal("http://[::1]:8080/orders/søk?q=café&region=eu", search.Url);
        Assert.Equal(CollectionBodyKind.Json, search.Body.Kind);
        Assert.Equal(["user-agent", "accept"], search.OmitHeaders);
        Assert.False(search.Settings.FollowRedirects);
        Assert.Equal(3, search.Settings.MaxRedirects);

        var query = collection.Root.Items.OfType<CollectionRequest>().Single(r => r.Name == "Orders query");
        Assert.Equal(CollectionRequestKind.GraphQL, query.Kind);
        Assert.StartsWith("query Orders($first: Int)", query.Body.GraphQLQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Everything_the_collection_doesnt_hold_as_the_export_had_it_is_in_the_report()
    {
        var read = await ReadFixtureAsync("reported");

        (string Where, string Start)[] expected =
            [
                ("Collection", "Its pre-request script wasn't imported"),
                ("Collection", "Its OAuth 2.0 auth wasn't imported"),
                ("Charges", "Its tests weren't imported"),
                ("Charges", "Its variable wasn't imported"),
                ("Charges / Create charge", "Its maxRedirects isn't a number of 0 or more"),
                ("Charges / Create charge", "Postman's strictSSL setting has no Bruno equivalent"),
                ("Charges / Create charge", "Its pre-request script wasn't imported"),
                ("Charges / Create charge", "Its tests weren't imported"),
                ("Charges / Create charge", "Its 2 saved responses (examples) weren't imported"),
                ("Charges / Create charge", "Its proxy setting has no place in a Bruno request"),
                ("Charges / Create charge", "Its multipart form was imported for Bruno, but INU doesn't send multipart forms yet"),
                ("Charges / Refund", "NTLM's workstation has no Bruno equivalent"),
                ("Item 2", "Skipped: it isn't a folder or a request"),
                ("No method", "Skipped: it has no method"),
                ("Hawk", "Postman's hawk auth has no Bruno equivalent"),
                ("OAuth 1", "Its OAuth 1.0 auth wasn't imported"),
                ("Export", "Its file body's content type is application/octet-stream"),
                ("Export", "Its body is a file on the computer that exported it"),
            ];
        Assert.Equal(expected.Select(e => e.Where), read.Notes.Select(n => n.Where));
        foreach (var (note, (_, start)) in read.Notes.Zip(expected))
        {
            Assert.StartsWith(start, note.Message, StringComparison.Ordinal);
        }

        // A script with nothing in it, like the collection's empty test, isn't worth a note.
        Assert.DoesNotContain(read.Notes, n => n.Where == "Collection" && n.Message.Contains("tests", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_named_for_the_collections_own_file_is_saved_beside_it_with_a_note()
    {
        var read = await ReadFixtureAsync("reported");
        var notes = read.Notes.ToList();

        var yaml = CollectionImport.Files(read.Collection!, read.Collection!.Name, CollectionImportFormat.Yaml, notes);
        Assert.Contains(yaml, f => f.RelativePath == "opencollection (1).yml" && f.Text.Contains("name: opencollection", StringComparison.Ordinal));
        Assert.Contains(notes, n => n.Where == "opencollection" && n.Message.StartsWith("Saved as opencollection (1).yml", StringComparison.Ordinal));

        // In .bru, opencollection.bru is just a request.
        notes = [.. read.Notes];
        var bru = CollectionImport.Files(read.Collection!, read.Collection!.Name, CollectionImportFormat.Bru, notes);
        Assert.Contains(bru, f => f.RelativePath == "opencollection.bru");
        Assert.Equal(read.Notes.Count, notes.Count);
    }

    [Theory]
    [InlineData(CollectionImportFormat.Yaml)]
    [InlineData(CollectionImportFormat.Bru)]
    public async Task A_taken_folder_name_gets_a_number_as_in_Bruno(CollectionImportFormat format)
    {
        Directory.CreateDirectory(Path.Combine(_location, "Orders API"));
        await File.WriteAllTextAsync(Path.Combine(_location, "Orders API - 1"), "a file, not a folder", Token);

        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, format, Disk, Token);

        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(_location, "Orders API - 2"), result.Directory);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_location, "Orders API")));
        if (format == CollectionImportFormat.Yaml)
        {
            Assert.Contains("info:\n  name: Orders API - 2\n", await File.ReadAllTextAsync(Path.Combine(result.Directory!, "opencollection.yml"), Token), StringComparison.Ordinal);
        }
        else
        {
            // bruno.json takes the new name; collection.bru's meta keeps the export's, as Bruno's import writes them.
            Assert.Contains("\"name\": \"Orders API - 2\"", await File.ReadAllTextAsync(Path.Combine(result.Directory!, "bruno.json"), Token), StringComparison.Ordinal);
            Assert.StartsWith("meta {\n  name: Orders API\n}", await File.ReadAllTextAsync(Path.Combine(result.Directory!, "collection.bru"), Token), StringComparison.Ordinal);
        }

        var opened = await CollectionFormats.OpenAsync(result.Directory!, Disk, Token);
        Assert.True(opened.Succeeded, opened.Error);
    }

    [Fact]
    public void Names_that_are_one_file_name_apart_are_numbered_as_Bruno_numbers_them()
    {
        var read = Read(Collection(
            Request("a/b", "GET"),
            Request("a-b", "GET"),
            Request("A-B", "GET"),
            Request("a/b", "GET"),
            Folder("x:y", Request("one", "GET")),
            Folder("x-y", Request("two", "GET")),
            Folder("environments", Request("three", "GET")),
            Folder("...", Request("four", "GET"))));
        var notes = new List<ImportNote>();
        var files = CollectionImport.Files(read.Collection!, "C", CollectionImportFormat.Yaml, notes);

        Assert.Equal(
            [
                "opencollection.yml",
                "a-b.yml", "a-b (1).yml", "A-B (2).yml", "a-b_1.yml",
                "x-y/folder.yml", "x-y/one.yml",
                "x-y (1)/folder.yml", "x-y (1)/two.yml",
                "environments (1)/folder.yml", "environments (1)/three.yml",
                "Untitled Folder/folder.yml", "Untitled Folder/four.yml",
            ],
            files.Select(f => f.RelativePath));

        // The second a/b is a/b_1 in Bruno, so a-b_1.yml. Only folders INU named apart from Bruno
        // have notes: Bruno writes x-y's requests into the first x-y, environments' where its
        // environments are, and ...'s into the collection's own folder.
        Assert.Equal(["x-y", "environments", "..."], notes.Select(n => n.Where));
    }

    [Fact]
    public void A_wrapped_export_reads_as_the_collection_inside_it()
    {
        var plain = Read(Collection(Request("Ping", "GET")));
        var wrapped = Read($"{{\"collection\": {Collection(Request("Ping", "GET"))}}}");

        Assert.Null(wrapped.Error);
        Assert.Equal(
            CollectionImport.Files(plain.Collection!, "C", CollectionImportFormat.Yaml).Select(f => f.Text),
            CollectionImport.Files(wrapped.Collection!, "C", CollectionImportFormat.Yaml).Select(f => f.Text));
    }

    [Theory]
    [InlineData("", "it isn't JSON")]
    [InlineData("{\"info\": {\"name\": \"x\", \"schema\": \"https://schema.getpostman.com/json/collection/v1.0.0/collection.json\"}}", "only Postman Collection v2.0 and v2.1 can be imported")]
    [InlineData("{\"id\": \"1\", \"name\": \"v1\", \"requests\": []}", "it has no info block")]
    [InlineData("{\"_type\": \"export\", \"__export_format\": 4, \"resources\": []}", "it has no info block")]
    [InlineData("[1, 2]", "it has no info block")]
    public async Task Only_Postman_v2_collections_are_imported_and_anything_else_says_what_it_is(string json, string error)
    {
        var path = Path.Combine(_location, "export.json");
        await File.WriteAllTextAsync(path, json, Token);

        var result = await CollectionImport.ImportAsync(path, _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Null(result.Directory);
        Assert.Contains(error, result.Error, StringComparison.Ordinal);
        Assert.StartsWith("Couldn't import export.json: ", result.Error, StringComparison.Ordinal);
        Assert.Equal([path], Directory.GetFileSystemEntries(_location));
    }

    [Fact]
    public async Task An_export_that_cant_be_read_is_said_not_thrown()
    {
        var result = await CollectionImport.ImportAsync(Path.Combine(_location, "missing.json"), _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Null(result.Directory);
        Assert.StartsWith($"Couldn't read {Path.Combine(_location, "missing.json")}: ", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_disk_leaves_nothing_behind()
    {
        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, CollectionImportFormat.Yaml, new FullDiskFileSystem(), Token);

        Assert.Null(result.Directory);
        Assert.Contains("No space left on device", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(_location));
    }

    [Fact]
    public async Task A_write_that_fails_halfway_takes_back_every_file_and_folder_it_made()
    {
        var failing = new FailingFileSystem(failAfterWrites: 5);

        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, CollectionImportFormat.Bru, failing, Token);

        Assert.Null(result.Directory);
        Assert.Contains("the disk said no", result.Error, StringComparison.Ordinal);
        Assert.Equal(5, failing.Writes);
        Assert.Empty(Directory.GetFileSystemEntries(_location));
    }

    [Fact]
    public async Task Cancelling_takes_back_what_was_written()
    {
        using var cancel = new CancellationTokenSource();
        var failing = new FailingFileSystem(failAfterWrites: int.MaxValue, onWrite: count =>
        {
            if (count == 3)
            {
                cancel.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectionImport.ImportAsync(ExportPath("orders-api"), _location, CollectionImportFormat.Yaml, failing, cancel.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_location));
    }

    [Fact]
    public void Values_that_arent_text_become_text_as_JavaScript_writes_them()
    {
        var read = Read(Collection(
            """
            {"name": "Values", "request": {"method": "POST", "url": "http://localhost/",
              "header": [
                {"key": "X-Int", "value": 1},
                {"key": "X-Fraction", "value": 1.50},
                {"key": "X-Big", "value": 1e21},
                {"key": "X-Small", "value": 0.0000001},
                {"key": "X-Bool", "value": true},
                {"key": "X-Object", "value": {"b": [1, "two\n", null], "a": "é"}},
                {"key": "X-Null", "value": null},
                {"key": null, "value": null},
                "Plain: string header ",
                {"key": "X-Empty", "value": ""}
              ]}}
            """)
            .Replace("\"variable\": []", "\"variable\": [{\"key\": \"n\", \"value\": 12.0}, {\"key\": \"o\", \"value\": {\"k\": 1}}, {\"key\": \"z\", \"value\": null}, {\"key\": null, \"value\": null}]", StringComparison.Ordinal));
        var request = (ImportedRequest)read.Collection!.Items.Single();

        Assert.Equal(
            [
                ("X-Int", "1"), ("X-Fraction", "1.5"), ("X-Big", "1e+21"), ("X-Small", "1e-7"), ("X-Bool", "true"),
                ("X-Object", "{\"b\":[1,\"two\\n\",null],\"a\":\"é\"}"), ("X-Null", ""), ("Plain", "string header"), ("X-Empty", ""),
            ],
            request.Headers.Select(h => (h.Name, h.Value)));
        Assert.Equal([("n", "12"), ("o", "{\"k\":1}"), ("z", "")], read.Collection.Variables.Select(v => (v.Name, v.Value)));
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(100, "100")]
    [InlineData(123456789012345680000.0, "123456789012345680000")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1.5e-7, "1.5e-7")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(5e-324, "5e-324")]
    public void Numbers_are_written_as_JavaScripts_String_writes_them(double value, string expected) =>
        Assert.Equal(expected, JsValues.NumberToString(value));

    [Fact]
    public void A_raw_body_is_JSON_or_XML_by_its_Content_Type_when_its_options_dont_say()
    {
        var read = Read(Collection(
            """{"name": "A", "request": {"method": "POST", "url": "u", "header": [{"key": "Content-Type", "value": "application/problem+json"}], "body": {"mode": "raw", "raw": "{}"}}}""",
            """{"name": "A2", "request": {"method": "POST", "url": "u", "header": [{"key": "Content-Type", "value": "application/vnd.api+json"}], "body": {"mode": "raw", "raw": "{}"}}}""",
            """{"name": "B", "request": {"method": "POST", "url": "u", "header": [{"key": "Content-Type", "value": "text/xml", "disabled": true}, {"key": "content-type", "value": "text/xml"}], "body": {"mode": "raw", "raw": "<a/>"}}}""",
            """{"name": "C", "request": {"method": "POST", "url": "u", "header": [{"key": "Content-Type", "value": "application/json"}], "body": {"mode": "raw", "raw": "x", "options": {"raw": {"language": "text"}}}}}""",
            """{"name": "D", "request": {"method": "POST", "url": "u", "header": [], "body": {"mode": "raw"}}}"""));
        var requests = read.Collection!.Items.Cast<ImportedRequest>().ToList();

        // Bruno's test allows no dot before +json, so vnd.api+json is text, as in Bruno.
        Assert.Equal([ImportedBodyMode.Json, ImportedBodyMode.Text, ImportedBodyMode.Xml, ImportedBodyMode.Text, ImportedBodyMode.Text], requests.Select(r => r.Body.Mode));

        // A raw body with no text is `data: ""` in YAML and no block at all in .bru, as Bruno writes it.
        var d = requests[4];
        Assert.Contains("  body:\n    type: text\n    data: \"\"\n", CollectionImport.Files(read.Collection, "C", CollectionImportFormat.Yaml).Single(f => f.RelativePath == "D.yml").Text, StringComparison.Ordinal);
        Assert.DoesNotContain("body:text", CollectionImport.Files(read.Collection, "C", CollectionImportFormat.Bru).Single(f => f.RelativePath == "D.bru").Text, StringComparison.Ordinal);
        Assert.Null(d.Body.Text);
    }

    [Fact]
    public void A_variable_name_Bruno_cant_hold_is_changed_as_Bruno_changes_it_with_a_note()
    {
        var read = Read(Collection(Request("Ping", "GET")).Replace("\"variable\": []", "\"variable\": [{\"key\": \"api key\", \"value\": \"1\"}, {\"key\": \"região\", \"value\": \"2\"}, {\"key\": \"ok-1.x_y\", \"value\": \"3\"}]", StringComparison.Ordinal));

        Assert.Equal(["api_key", "regi_o", "ok-1.x_y"], read.Collection!.Variables.Select(v => v.Name));
        Assert.Equal(2, read.Notes.Count);
        Assert.Contains("Change every {{api key}} to {{api_key}}", read.Notes[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_URL_without_raw_is_put_together_from_its_parts_and_a_fragment_is_left_out_with_a_note()
    {
        var read = Read(Collection(
            """{"name": "Parts", "request": {"method": "GET", "url": {"host": ["", "example", "test"], "path": ["a", "b"], "query": [{"key": "q", "value": null}, {"key": null, "value": "x"}, {"key": "r", "value": "1"}]}}}""",
            """{"name": "Fragment", "request": {"method": "GET", "url": {"raw": "http://[::1]:8080/x#a#b"}}}"""));
        var requests = read.Collection!.Items.Cast<ImportedRequest>().ToList();

        Assert.Equal("http://example.test/a/b?q=&r=1", requests[0].Url);
        Assert.Equal("http://[::1]:8080/x", requests[1].Url);
        Assert.Equal([("Fragment", "The URL's fragment (#a#b) was left out, as Bruno leaves it out; servers never receive it.")], read.Notes.Select(n => (n.Where, n.Message)));
    }

    [Fact]
    public void Two_requests_of_one_name_in_a_folder_are_Name_and_Name_1_as_in_Bruno()
    {
        var read = Read(Collection(Request("Get", "GET"), Request("Get", "GET"), Folder("Get", Request("Get", "GET")), Folder("Get", Request("Get", "GET")), Request("Get", "GET")));

        Assert.Equal(["Get", "Get_1", "Get", "Get_1", "Get_2"], read.Collection!.Items.Select(i => i.Name));
        Assert.Equal([1, 2, 3, 4, 5], read.Collection.Items.Select(i => i.Seq));
    }

    private static string Collection(params string[] items) =>
        $$$"""{"info": {"name": "C", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json"}, "item": [{{{string.Join(", ", items)}}}], "variable": []}""";

    private static string Request(string name, string method) =>
        $$$"""{"name": {{{JsValues.StringifyText(name)}}}, "request": {"method": "{{{method}}}", "url": "http://localhost/"}}""";

    private static string Folder(string name, params string[] items) =>
        $$$"""{"name": {{{JsValues.StringifyText(name)}}}, "item": [{{{string.Join(", ", items)}}}]}""";

    /// <summary>The disk, until a number of files have been written; then every write fails as a refused write does.</summary>
    private sealed class FailingFileSystem(int failAfterWrites, Action<int>? onWrite = null) : IFileSystem
    {
        private readonly PhysicalFileSystem _disk = new();

        public int Writes { get; private set; }

        public void CreateDirectory(string path) => _disk.CreateDirectory(path);

        public bool FileExists(string path) => _disk.FileExists(path);

        public Task WriteAllBytesAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            if (Writes >= failAfterWrites)
            {
                return Task.FromException(new IOException("the disk said no"));
            }

            Writes++;
            onWrite?.Invoke(Writes);
            return _disk.WriteAllBytesAsync(path, bytes, cancellationToken);
        }

        public Stream CreateFile(string path) => _disk.CreateFile(path);

        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken) => _disk.ReadAllBytesAsync(path, cancellationToken);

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
}
