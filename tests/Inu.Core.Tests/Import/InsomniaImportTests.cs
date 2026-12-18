using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.Import;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Core.Tests.Import;

/// <summary>
/// M13c's acceptance in Core (decision 154): an Insomnia v4 export becomes a new collection written as
/// Bruno's app writes an import, in YAML or <c>.bru</c>, every file byte for byte as
/// <c>fixtures/insomnia/expected</c> holds it (written from Bruno's converter, filestore, and handler
/// source, fixtures/insomnia/README.md); INU opens what it wrote with nothing broken; and what
/// Bruno's importer leaves out is in the import's report. The inline exports below are the awkward
/// cases the fixtures don't hold on their own.
/// </summary>
public sealed class InsomniaImportTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "fixtures", "insomnia");
    private static readonly PhysicalFileSystem Disk = new();
    private readonly string _location = Path.Combine(Path.GetTempPath(), "inu-insomnia-" + Guid.NewGuid().ToString("N"));
    private readonly string _exports = Path.Combine(Path.GetTempPath(), "inu-insomnia-exports-" + Guid.NewGuid().ToString("N"));

    public InsomniaImportTests()
    {
        Directory.CreateDirectory(_location);
        Directory.CreateDirectory(_exports);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_location, recursive: true);
        Directory.Delete(_exports, recursive: true);
    }

    public static TheoryData<string, CollectionImportFormat> Exports() => new()
    {
        { "orders-api", CollectionImportFormat.Yaml },
        { "orders-api", CollectionImportFormat.Bru },
        { "reported", CollectionImportFormat.Yaml },
        { "reported", CollectionImportFormat.Bru },
    };

    private static string ExportPath(string name) => Path.Combine(Fixtures, name + ".insomnia.json");

    private static string Expected(string name, CollectionImportFormat format) =>
        Path.Combine(Fixtures, "expected", name, format == CollectionImportFormat.Yaml ? "yml" : "bru");

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static ImportReadResult Read(string json) => ExportReader.Read(Encoding.UTF8.GetBytes(json));

    private static async Task<ImportReadResult> ReadFixtureAsync(string name) =>
        ExportReader.Read(await File.ReadAllBytesAsync(ExportPath(name), Token));

    /// <summary>A workspace and the resources given after it, as one export.</summary>
    private static string Export(params string[] resources) =>
        "{\"_type\":\"export\",\"__export_format\":4,\"resources\":[{\"_id\":\"wrk\",\"_type\":\"workspace\",\"parentId\":null,\"name\":\"Inline\"}"
        + (resources.Length == 0 ? "" : "," + string.Join(",", resources)) + "]}";

    private static string Request(string id, string parent, string name, string extra = "") =>
        $"{{\"_id\":\"{id}\",\"_type\":\"request\",\"parentId\":\"{parent}\",\"name\":\"{name}\",\"method\":\"GET\",\"url\":\"http://localhost/x\",\"body\":{{}},\"headers\":[],\"parameters\":[],\"authentication\":{{}}{extra}}}";

    private static string Folder(string id, string parent, string name) =>
        $"{{\"_id\":\"{id}\",\"_type\":\"request_group\",\"parentId\":\"{parent}\",\"name\":\"{name}\"}}";

    private static ImportedRequest FindRequest(IReadOnlyList<ImportedItem> items, string name) =>
        FindOrNull(items, name) ?? throw new InvalidOperationException($"no request named {name}");

    private static ImportedRequest? FindOrNull(IReadOnlyList<ImportedItem> items, string name)
    {
        foreach (var item in items)
        {
            if (item is ImportedRequest request && request.Name == name)
            {
                return request;
            }

            if (item is ImportedFolder folder && FindOrNull(folder.Items, name) is { } inside)
            {
                return inside;
            }
        }

        return null;
    }

    private static bool Reported(ImportReadResult read, string where, string text) =>
        read.Notes.Any(n => n.Where == where && n.Message.Contains(text, StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task Every_file_is_written_as_Brunos_import_writes_it(string name, CollectionImportFormat format)
    {
        var read = await ReadFixtureAsync(name);
        Assert.Null(read.Error);
        var files = CollectionImport.Files(read.Collection!, read.Collection!.Name, format, [.. read.Notes]);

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
    public async Task An_import_writes_a_new_folder_as_its_files_and_directories_Bruno_writes_them(string name, CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath(name), _location, format, Disk, Token);

        Assert.Null(result.Error);
        Assert.Equal("Insomnia", result.Source);
        var expected = Expected(name, format);
        var written = Directory.GetFiles(result.Directory!, "*", SearchOption.AllDirectories);
        Assert.Equal(
            Directory.GetFiles(expected, "*", SearchOption.AllDirectories).Select(p => Relative(expected, p)).Order(StringComparer.Ordinal),
            written.Select(p => Relative(result.Directory!, p)).Order(StringComparer.Ordinal));
        foreach (var path in written)
        {
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(expected, Relative(result.Directory!, path)), Token), await File.ReadAllBytesAsync(path, Token));
        }

        Assert.Single(Directory.GetDirectories(_location));
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task INU_opens_what_it_imported_with_every_request_and_nothing_broken(string name, CollectionImportFormat format)
    {
        var result = await CollectionImport.ImportAsync(ExportPath(name), _location, format, Disk, Token);
        var opened = await CollectionFormats.OpenAsync(result.Directory!, Disk, Token);

        Assert.True(opened.Succeeded, opened.Error);
        Assert.Empty(opened.Collection!.BrokenFiles);
        Assert.Equal(result.Collection!.RequestCount, opened.Collection.RequestCount);
        Assert.Equal(format == CollectionImportFormat.Yaml ? ".yml" : ".bru", opened.Collection.RequestExtension);
    }

    [Fact]
    public async Task A_request_opened_from_an_import_and_saved_unchanged_leaves_its_file_as_imported()
    {
        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, CollectionImportFormat.Bru, Disk, Token);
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
            var saved = await CollectionEditor.SaveRequestAsync(request, CollectionRequestContent.Of(request), Disk, Token);
            Assert.True(saved.Succeeded, $"{request.Name}: {saved.Error}");
            Assert.Equal(imported, await File.ReadAllTextAsync(request.Path, Token));
        }
    }

    [Fact]
    public async Task Requests_in_a_folder_are_written_once_though_Bruno_writes_each_twice()
    {
        var result = await CollectionImport.ImportAsync(ExportPath("orders-api"), _location, CollectionImportFormat.Yaml, Disk, Token);

        var users = Directory.GetFiles(Path.Combine(result.Directory!, "Users"), "*.yml").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Create user.yml", "Get user.yml", "List users.yml", "List users_1.yml"], users);
        Assert.DoesNotContain(Directory.GetFiles(result.Directory!, "*", SearchOption.AllDirectories), p => p.Contains("(1)", StringComparison.Ordinal));
        Assert.Contains(result.Notes, n => n.Where == "Collection" && n.Message.Contains("writes each of the 5 requests in a folder twice", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Requests_come_after_the_folders_whatever_order_the_export_lists_them_in()
    {
        var read = await ReadFixtureAsync("orders-api");

        var root = read.Collection!.Items;
        Assert.IsType<ImportedFolder>(root[0]);
        Assert.Equal(["Health", "Me (GraphQL)", "Sign in", "Upload avatar", "XML", "Search: orders?", "Notes", "Keyed", "Raw image", "Stray"], root.Skip(1).Select(i => i.Name));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], root.Skip(1).Select(i => i.Seq));
    }

    [Fact]
    public async Task Insomnia_variables_are_written_as_Brunos_names_them()
    {
        var read = await ReadFixtureAsync("orders-api");

        var get = FindRequest(read.Collection!.Items, "Get user");
        Assert.Equal("{{base_url}}/users/:id", get.Url);
        Assert.Equal("{{request_id}}", get.Headers.Single(h => h.Name == "X-Request-Id").Value);
        Assert.Equal("{{password}}", get.Auth.Field("password"));
    }

    [Theory]
    [InlineData("{{ _.a }}", "{{a}}")]
    [InlineData("{{_.a}}", "{{a}}")]
    [InlineData("{{ a_.b }}", "{{ab}}")]
    [InlineData("{{ _.a }} and {{ _.a }}", "{{a}} and {{a}}")]
    [InlineData("東京 {{ _.x }}", "東京 {{x}}")]
    [InlineData("{{ _.a }} {{a}}", "{{a}} {{a}}")]
    [InlineData("{{ _.a$&b }}", "{{a{{ _.a$&b }}b}}")]
    [InlineData("no variables at all", "no variables at all")]
    [InlineData("{{ open", "{{ open")]
    public void A_variable_loses_its_underscore_and_spaces_as_Bruno_loses_them(string value, string expected) =>
        Assert.Equal(expected, InsomniaExport.NormalizeVariables(value));

    [Fact]
    public async Task Each_environment_takes_the_base_over_which_its_own_variables_are_merged()
    {
        var read = await ReadFixtureAsync("orders-api");

        Assert.Equal(["Base Environment", "Staging", "Environment 3"], read.Collection!.Environments.Select(e => e.Name));
        var staging = read.Collection.Environments[1];
        Assert.Equal(["base_url", "token", "retries", "nested.region", "nested.zones[0]", "nested.zones[1]", "multiline", "debug", "empty", "extra"], staging.Variables.Select(v => v.Name));
        Assert.Equal("https://staging.example.test", staging.Variables[0].Value);
        Assert.Equal("line one\nline two", staging.Variables[6].Value);
        Assert.Equal("false", staging.Variables[7].Value);
    }

    [Fact]
    public void Variables_are_in_JavaScripts_key_order_whatever_order_the_export_wrote_them()
    {
        var read = Read(Export("{\"_id\":\"env\",\"_type\":\"environment\",\"parentId\":\"wrk\",\"name\":\"Order\",\"data\":{\"b\":1,\"2\":\"x\",\"1\":\"y\",\"a\":{\"z\":1,\"y\":2}}}"));

        Assert.Equal(["1", "2", "b", "a.z", "a.y"], read.Collection!.Environments[0].Variables.Select(v => v.Name));
    }

    [Fact]
    public void A_key_written_twice_in_an_environment_keeps_its_first_place_and_takes_its_last_value()
    {
        var read = Read(Export("{\"_id\":\"env\",\"_type\":\"environment\",\"parentId\":\"wrk\",\"name\":\"Twice\",\"data\":{\"x\":\"1\",\"y\":\"2\",\"x\":\"3\"}}"));

        var variables = read.Collection!.Environments[0].Variables;
        Assert.Equal(["x", "y"], variables.Select(v => v.Name));
        Assert.Equal(["3", "2"], variables.Select(v => v.Value));
    }

    [Fact]
    public async Task A_second_environment_of_one_name_is_written_apart_and_reported()
    {
        var result = await CollectionImport.ImportAsync(ExportPath("reported"), _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Equal(["Dup", "Dup"], result.Collection!.Environments.Select(e => e.Name));
        Assert.True(File.Exists(Path.Combine(result.Directory!, "environments", "Dup (1).yml")));
        Assert.Contains(result.Notes, n => n.Message.Contains("Saved as Dup (1).yml, since Dup.yml is another environment's file.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_graphql_variables_are_written_as_JavaScript_writes_them_indented()
    {
        var read = await ReadFixtureAsync("orders-api");

        Assert.Equal("{\n  \"id\": 1,\n  \"tags\": [],\n  \"nested\": {\n    \"a\": null\n  }\n}", FindRequest(read.Collection!.Items, "Me (GraphQL)").Body.GraphQLVariables);
    }

    [Fact]
    public async Task Basic_and_bearer_auth_are_written_and_other_auth_is_No_Auth_and_reported()
    {
        var read = await ReadFixtureAsync("orders-api");

        Assert.Equal("basic", FindRequest(read.Collection!.Items, "Get user").Auth.Mode);
        Assert.Equal("{{token}}", FindRequest(read.Collection.Items, "List users").Auth.Field("token"));
        Assert.Equal("bearer", FindRequest(read.Collection.Items, "List users").Auth.Mode);
        Assert.Equal("none", FindRequest(read.Collection.Items, "Keyed").Auth.Mode);
        Assert.True(Reported(read, "Keyed", "Its apikey auth isn't imported"));
        Assert.Equal("none", FindRequest(read.Collection.Items, "Health").Auth.Mode);
    }

    [Fact]
    public async Task A_file_body_is_left_out_and_reported_and_a_text_body_without_a_type_is_dropped_and_reported()
    {
        var read = await ReadFixtureAsync("orders-api");

        var raw = FindRequest(read.Collection!.Items, "Raw image");
        Assert.Equal(ImportedBodyMode.None, raw.Body.Mode);
        Assert.True(Reported(read, "Raw image", "Its body is the file /tmp/x.png, which isn't imported"));

        var stray = FindRequest(read.Collection.Items, "Stray");
        Assert.Equal(ImportedBodyMode.None, stray.Body.Mode);
        Assert.True(Reported(read, "Stray", "Its body has text but no type"));
    }

    [Fact]
    public async Task A_multipart_file_field_is_written_as_an_empty_text_field_and_reported()
    {
        var read = await ReadFixtureAsync("orders-api");

        var fields = FindRequest(read.Collection!.Items, "Upload avatar").Body.Multipart;
        Assert.Equal(["title", "avatar"], fields.Select(f => f.Name));
        Assert.All(fields, f => Assert.False(f.IsFile));
        Assert.Equal("", fields[1].Value);
        Assert.True(Reported(read, "Upload avatar", "Its field avatar is a file"));
    }

    [Fact]
    public async Task A_GET_with_a_body_is_written_as_it_was_sent()
    {
        var read = await ReadFixtureAsync("orders-api");

        var search = FindRequest(read.Collection!.Items, "Search: orders?");
        Assert.Equal("GET", search.Method);
        Assert.Equal(ImportedBodyMode.Json, search.Body.Mode);
        Assert.Equal("{\"q\":\"tokyo\"}", search.Body.Text);
        Assert.Equal(["東京 タワー", "{{tag}}"], search.Params.Select(p => p.Value));
    }

    [Fact]
    public async Task Duplicate_and_mixed_case_headers_are_kept_in_order_with_their_case()
    {
        var read = await ReadFixtureAsync("orders-api");

        var headers = FindRequest(read.Collection!.Items, "List users").Headers;
        Assert.Equal(["Accept", "accept"], headers.Select(h => h.Name));
        Assert.Equal([true, false], headers.Select(h => h.Enabled));
    }

    [Fact]
    public void A_URL_with_IPv6_a_port_and_Unicode_reaches_the_request_as_written()
    {
        var read = Read(Export(Request("req", "wrk", "Address", ",\"settingEncodeUrl\":true").Replace("http://localhost/x", "http://[::1]:8080/人/{{ _.id }}?q=東京")));

        Assert.Equal("http://[::1]:8080/人/{{id}}?q=東京", FindRequest(read.Collection!.Items, "Address").Url);
    }

    [Fact]
    public void Requests_that_Insomnia_leaves_settings_on_keep_URL_encoding_and_turn_it_off_only_when_told()
    {
        var read = Read(Export(
            Request("on", "wrk", "On"),
            Request("off", "wrk", "Off", ",\"settingEncodeUrl\":false"),
            Request("nested", "wrk", "Nested", ",\"settings\":{\"encodeUrl\":false}")));

        Assert.True(FindRequest(read.Collection!.Items, "On").Settings.EncodeUrl);
        Assert.False(FindRequest(read.Collection.Items, "Off").Settings.EncodeUrl);
        Assert.False(FindRequest(read.Collection.Items, "Nested").Settings.EncodeUrl);
    }

    [Fact]
    public async Task Descriptions_and_settings_Bruno_does_not_read_are_reported_where_they_are_set()
    {
        var read = await ReadFixtureAsync("orders-api");

        Assert.True(Reported(read, "Health", "Its description isn't imported"));
        Assert.True(Reported(read, "Health", "Its settingSendCookies setting isn't imported"));
        Assert.True(Reported(read, "Search: orders?", "Its settingSendCookies setting isn't imported"));
    }

    [Fact]
    public async Task Everything_in_the_reported_export_Bruno_leaves_out_is_in_the_report()
    {
        var read = await ReadFixtureAsync("reported");

        Assert.Equal("Reported", read.Collection!.Name);
        Assert.True(Reported(read, "Collection", "The export holds 2 workspaces; only Reported is imported"));
        Assert.True(Reported(read, "Collection", "The workspace has 3 base environments; only the first is imported"));
        Assert.True(Reported(read, "Collection", "1 gRPC request isn't imported"));
        Assert.True(Reported(read, "Collection", "1 WebSocket request isn't imported"));
        Assert.True(Reported(read, "Collection", "The export's cookie jar holds 1 cookie, which isn't imported"));
        Assert.True(Reported(read, "Collection", "1 request or folder whose folder isn't in the export isn't imported"));
        Assert.True(Reported(read, "No method", "Skipped: it has no method"));
        Assert.True(Reported(read, "OAuth call", "Its oauth2 auth isn't imported"));
        Assert.True(Reported(read, "OAuth call", "Its settingFollowRedirects, settingDisableRenderRequestBody settings aren't imported"));
        Assert.True(Reported(read, "OAuth call", "Its description isn't imported"));
        Assert.Equal(["OAuth call"], read.Collection.Items.Select(i => i.Name));
    }

    [Fact]
    public void A_folder_whose_own_parent_chain_loops_is_read_once_and_the_read_ends()
    {
        // Two folders share one id, and the second is its own parent: Bruno's importer would recurse forever.
        var read = Read(Export(Folder("x", "wrk", "A"), Folder("x", "x", "B")));

        Assert.Null(read.Error);
        var a = Assert.IsType<ImportedFolder>(Assert.Single(read.Collection!.Items));
        Assert.Equal("A", a.Name);
        var b = Assert.IsType<ImportedFolder>(Assert.Single(a.Items));
        Assert.Equal("B", b.Name);
        Assert.Empty(b.Items);
    }

    [Fact]
    public void An_export_with_no_workspace_is_refused_saying_what_to_export()
    {
        var read = Read("{\"_type\":\"export\",\"__export_format\":4,\"resources\":[]}");

        Assert.Null(read.Collection);
        Assert.Equal("it holds no workspace, so there's no collection to import. Export the workspace from Insomnia again.", read.Error);
    }

    [Fact]
    public void An_Insomnia_5_export_is_refused_by_name()
    {
        var read = Read("{\"type\":\"collection.insomnia.rest/5.0\",\"collection\":[]}");

        Assert.Null(read.Collection);
        Assert.StartsWith("it's an Insomnia 5 export, which INU doesn't read yet.", read.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_with_no_requests_is_made_as_a_directory_with_no_file_of_its_own()
    {
        var export = Path.Combine(_exports, "empty.json");
        await File.WriteAllTextAsync(export, Export(Folder("empty", "wrk", "Empty")), Token);

        var result = await CollectionImport.ImportAsync(export, _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Null(result.Error);
        Assert.True(Directory.Exists(Path.Combine(result.Directory!, "Empty")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(result.Directory!, "Empty")));
    }

    [Fact]
    public async Task An_export_named_with_nothing_a_folder_can_hold_is_written_as_Untitled_Collection()
    {
        var export = Path.Combine(_exports, "dots.json");
        await File.WriteAllTextAsync(export, "{\"_type\":\"export\",\"__export_format\":4,\"resources\":[{\"_id\":\"wrk\",\"_type\":\"workspace\",\"parentId\":null,\"name\":\"...\"}]}", Token);

        var result = await CollectionImport.ImportAsync(export, _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Null(result.Error);
        Assert.Equal(Path.Combine(_location, "Untitled Collection"), result.Directory);
        Assert.True(File.Exists(Path.Combine(_location, "Untitled Collection", "opencollection.yml")));
        Assert.Empty(Directory.GetFiles(_location));
    }

    [Fact]
    public async Task A_export_that_isnt_JSON_is_refused_as_Postmans_error_always_was()
    {
        await File.WriteAllTextAsync(Path.Combine(_exports, "bad.json"), "{ not json", Token);

        var result = await CollectionImport.ImportAsync(Path.Combine(_exports, "bad.json"), _location, CollectionImportFormat.Yaml, Disk, Token);

        Assert.Null(result.Directory);
        Assert.StartsWith("Couldn't import bad.json: it isn't JSON", result.Error, StringComparison.Ordinal);
    }
}
