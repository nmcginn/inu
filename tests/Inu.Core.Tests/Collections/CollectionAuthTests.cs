using System.Text;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Core.Tests.Http;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M11's first slice (decision 130): a collection request's Basic, Bearer, and API key auth, its own
/// or inherited, is sent as <c>@usebruno/cli</c> 4.4.0 sends it, its <c>{{variables}}</c> filled in,
/// from either file format; every other mode is a note. The echo fixture returns the raw request,
/// so each test compares the bytes the server received.
/// </summary>
public sealed class CollectionAuthTests(ServerFixture fixture)
{
    private const string Root = "opencollection: 1.0.0\ninfo:\n  name: Shop\n";

    private const string BrunoJson = "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n";

    private string Echo => fixture.Server.Url("/echo");

    private string Host => $"127.0.0.1:{fixture.Server.HttpPort}";

    /// <summary>A YAML request; <paramref name="auth"/> is the <c>http.auth</c> value's lines, or a scalar after <c>auth: </c>.</summary>
    private static string Yaml(string url, string auth, string headers = "", string variables = "") =>
        $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{url}\"\n{headers}  auth:{(auth.StartsWith('\n') ? auth : " " + auth)}\n"
        + (variables.Length > 0 ? $"\nruntime:\n  variables:\n{variables}" : "");

    private static string Folder(string name, string auth) => $"info:\n  name: {name}\n  type: folder\nrequest:\n  auth:{(auth.StartsWith('\n') ? auth : " " + auth)}\n";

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

    private static CollectionRequest Find(CollectionTree collection, string fileName)
    {
        static IEnumerable<CollectionItem> All(CollectionFolder folder) =>
            folder.Items.SelectMany(i => i is CollectionFolder child ? All(child) : [i]);
        return All(collection.Root).OfType<CollectionRequest>().Single(r => Path.GetFileName(r.Path) == fileName);
    }

    private static async Task<PreparedRequest> PrepareAsync(CollectionTree collection, string fileName)
    {
        var result = await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, fileName), new PhysicalFileSystem(), Token);
        Assert.Null(result.Error);
        return result.Request!;
    }

    private static async Task<string> SentAsync(PreparedRequest prepared)
    {
        var result = await Send.Async(prepared.ToRequestSpec(), prepared.Options);
        Assert.Equal(SendOutcome.Completed, result.Outcome);
        return result.BodyText();
    }

    private static string Basic(string credentials) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));

    [Fact]
    public async Task Basic_auth_reaches_the_server_as_Bruno_encodes_it_with_its_variables_filled_in()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: basic\n    username: \"{{user}}\"\n    password: \"pä:ss {{pw}}\"", variables: "    - name: user\n      value: Ada\n    - name: pw\n      value: 柴\n")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: {Basic("Ada:pä:ss 柴")}\r\n\r\n",
            await SentAsync(prepared));
        Assert.Equal(PreparedHeaderRole.Auth, prepared.Headers.Single(h => h.Name == "Authorization").Role);
        Assert.Empty(prepared.Notes);
    }

    [Fact]
    public async Task Basic_auth_with_no_username_or_password_sends_the_colon_as_Bruno_does()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: basic")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal(Basic(":"), prepared.Headers.Single(h => h.Name == "Authorization").Value);
    }

    [Fact]
    public async Task Bearer_auth_is_inherited_from_the_deepest_folder_that_sets_one_and_a_folder_set_to_none_passes_it_down()
    {
        // Bruno's mergeAuth: a folder whose auth is none or inherit doesn't change what's passed down.
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  auth:\n    type: bearer\n    token: from-collection\n"),
            ("api/folder.yml", Folder("API", "\n    type: bearer\n    token: \"{{token}}\"")),
            ("api/v2/folder.yml", Folder("V2", "none")),
            ("api/v2/r.yml", Yaml(Echo, "inherit", variables: "    - name: token\n      value: from-the-request\n")),
            ("other.yml", Yaml(Echo, "inherit")),
            ("own.yml", Yaml(Echo, "\n    type: bearer\n    token: its-own")),
            ("none.yml", Yaml(Echo, "none")));

        var nested = await PrepareAsync(collection, "r.yml");

        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: Bearer from-the-request\r\n\r\n",
            await SentAsync(nested));
        Assert.Equal("Bearer from-collection", (await PrepareAsync(collection, "other.yml")).Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Equal("Bearer its-own", (await PrepareAsync(collection, "own.yml")).Headers.Single(h => h.Name == "Authorization").Value);
        Assert.DoesNotContain((await PrepareAsync(collection, "none.yml")).Headers, h => h.Name == "Authorization");
    }

    [Fact]
    public async Task A_collection_set_to_none_or_with_no_auth_gives_an_inheriting_request_none()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  auth: none\n"),
            ("api/folder.yml", Folder("API", "inherit")),
            ("api/r.yml", Yaml(Echo, "inherit")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.DoesNotContain(prepared.Headers, h => h.Name == "Authorization");
        Assert.Empty(prepared.Notes);
    }

    [Fact]
    public async Task An_undefined_variable_in_a_token_is_sent_as_written_and_named()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: bearer\n    token: \"{{token}}\"")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal("Bearer {{token}}", prepared.Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Equal(["token"], prepared.UndefinedVariables);
        Assert.Contains(prepared.Notes, n => n.StartsWith("{{token}} isn't set", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_empty_token_sends_Bearer_and_a_space_as_Bruno_does()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: bearer\n    token: \"\"")));

        Assert.Contains("\r\nAuthorization: Bearer \r\n", await SentAsync(await PrepareAsync(collection, "r.yml")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_API_key_header_keeps_its_names_case_and_both_key_and_value_have_their_variables_filled_in()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: apikey\n    key: \"X-Api-KEY-{{v}}\"\n    value: \"k-{{v}}\"\n    placement: header", variables: "    - name: v\n      value: \"2\"\n")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.EndsWith("Accept: */*\r\nX-Api-KEY-2: k-2\r\n\r\n", await SentAsync(prepared), StringComparison.Ordinal);
        Assert.Equal(["X-Api-KEY-2"], prepared.SecretHeaders);
        Assert.Empty(prepared.SecretQueryParameters);
    }

    [Theory]
    [InlineData("/echo", "/echo?api_key=s3cr%C3%A9t+%26%3D")]
    [InlineData("/echo?", "/echo?api_key=s3cr%C3%A9t+%26%3D")]
    // The URL's other pairs stay as written: %20 and + aren't rewritten as URLSearchParams would.
    [InlineData("/echo?a=%20b+c&flag", "/echo?a=%20b+c&flag&api_key=s3cr%C3%A9t+%26%3D")]
    // URLSearchParams.set: the first pair of the name (compared decoded) takes the value, the others go.
    [InlineData("/echo?api%5Fkey=old&x=1&api_key=older", "/echo?api_key=s3cr%C3%A9t+%26%3D&x=1")]
    [InlineData("/echo?x=1&", "/echo?x=1&api_key=s3cr%C3%A9t+%26%3D")]
    [InlineData("/echo?q=%E7%8A%AC&柴=犬", "/echo?q=%E7%8A%AC&%E6%9F%B4=%E7%8A%AC&api_key=s3cr%C3%A9t+%26%3D")]
    public async Task An_API_key_in_the_query_is_set_as_URLSearchParams_sets_it_and_reaches_the_server(string path, string sent)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(fixture.Server.Url(path), "\n    type: apikey\n    key: api_key\n    value: \"s3crét &=\"\n    placement: query")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.StartsWith($"GET {sent} HTTP/1.1\r\n", await SentAsync(prepared), StringComparison.Ordinal);
        Assert.DoesNotContain(prepared.Headers, h => h.Role == PreparedHeaderRole.Auth);
        Assert.Equal(["api_key"], prepared.SecretQueryParameters);
        Assert.Equal(["Its API key auth adds api_key to the URL's query when it's sent, as Bruno does."], prepared.Notes);
    }

    [Theory]
    [InlineData("http://[::1]:8080/x#top", "http://[::1]:8080/x?k=v#top")]
    [InlineData("http://h.test:81/x?a=1#f?g", "http://h.test:81/x?a=1&k=v#f?g")]
    [InlineData("http://h.test/ü/?ü=1", "http://h.test/ü/?ü=1&k=v")]
    [InlineData("http://h.test/?k", "http://h.test/?k=v")]
    [InlineData("http://h.test/?k+=1&k=2", "http://h.test/?k+=1&k=v")]
    public void Setting_a_query_parameter_leaves_the_fragment_IPv6_hosts_ports_and_Unicode_as_written(string url, string expected)
    {
        Assert.Equal(expected, CollectionRequestPreparer.SetQueryParameter(url, "k", "v"));
    }

    [Fact]
    public async Task The_auth_header_is_sent_in_place_of_a_header_of_its_name_whatever_its_case_and_says_so_when_it_was_the_request_s_own()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  headers:\n    - name: AUTHORIZATION\n      value: from-collection\n"),
            ("r.yml", Yaml(
                Echo,
                "\n    type: bearer\n    token: t",
                headers: "  headers:\n    - name: X-Before\n      value: \"1\"\n    - name: authorization\n      value: mine\n    - name: Authorization\n      value: also-mine\n    - name: authorization\n      value: off\n      disabled: true\n    - name: x-dup\n      value: a\n    - name: X-DUP\n      value: b\n")));

        var prepared = await PrepareAsync(collection, "r.yml");

        // The collection's header was already replaced by the request's own, in its place; the
        // auth's takes that place, and the request's second one isn't sent.
        Assert.Equal(
            $"GET /echo HTTP/1.1\r\nHost: {Host}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nAuthorization: Bearer t\r\nX-Before: 1\r\nx-dup: a\r\nX-DUP: b\r\n\r\n",
            await SentAsync(prepared));
        Assert.Contains(prepared.Headers, h => h is { Name: "authorization", Value: "off", Enabled: false });
        Assert.Equal(["Its Bearer token auth sends Authorization in place of the request's own Authorization header, as Bruno does."], prepared.Notes);
    }

    [Fact]
    public async Task An_inherited_auth_replacing_only_an_inherited_header_needs_no_note()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  headers:\n    - name: X-Key\n      value: from-collection\n"),
            ("api/folder.yml", Folder("API", "\n    type: apikey\n    key: x-key\n    value: k\n    placement: header")),
            ("api/r.yml", Yaml(Echo, "inherit")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal([new PreparedHeader("x-key", "k", true, PreparedHeaderRole.Auth)], prepared.Headers.Where(h => h.Name.Equals("X-Key", StringComparison.OrdinalIgnoreCase)));
        Assert.Empty(prepared.Notes);
    }

    [Theory]
    // filestore reads a YAML field as `value || null`: an API key with no value is a null header, which axios leaves out.
    [InlineData("    key: X-Key\n    placement: header", "Its API key auth has no value, so X-Key isn't sent, as Bruno leaves it out. Give it a value in Bruno or the file.", null)]
    // URLSearchParams.set(key, null) writes "null".
    [InlineData("    key: k\n    value: \"\"\n    placement: query", "Its API key auth has no value, so k=null is added to the URL's query, as Bruno adds it. Give it a value in Bruno or the file.", "?k=null")]
    [InlineData("    value: v\n    placement: header", "Its API key auth names no key, so INU adds nothing for it. Give it a key in Bruno or the file.", null)]
    [InlineData("    key: k\n    value: v", "Its API key auth doesn't say where its key goes, so Bruno adds nothing for it, and neither does INU. Choose header or query parameter in Bruno, or set placement in the file.", null)]
    [InlineData("    key: k\n    value: v\n    placement: queryparams", "Its API key auth doesn't say where its key goes, so Bruno adds nothing for it, and neither does INU. Choose header or query parameter in Bruno, or set placement in the file.", null)]
    public async Task An_API_key_missing_a_part_sends_what_Bruno_sends_and_says_why(string fields, string note, string? query)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml("http://api.test/x", "\n    type: apikey\n" + fields)));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal([note], prepared.Notes);
        Assert.Equal("http://api.test/x" + query, prepared.Url);
        Assert.DoesNotContain(prepared.Headers, h => h.Role == PreparedHeaderRole.Auth);
    }

    [Theory]
    [InlineData("awsv4", "Bruno would add its AWS Signature v4 auth. INU doesn't apply AWS Signature v4 auth yet, so it's sent without it.")]
    [InlineData("digest", "Bruno would add its Digest auth. INU doesn't apply Digest auth yet, so it's sent without it.")]
    [InlineData("oauth2", "Bruno would add its OAuth 2.0 auth. INU doesn't apply OAuth 2.0 auth yet, so it's sent without it; add an Authorization header to send it.")]
    [InlineData("custom-mode", "Bruno would add its custom-mode auth. INU doesn't apply custom-mode auth yet, so it's sent without it.")]
    public async Task A_mode_INU_does_not_apply_is_sent_without_it_and_said(string mode, string note)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("api/folder.yml", Folder("API", $"\n    type: {mode}")),
            ("api/r.yml", Yaml("http://api.test/x", "inherit")),
            ("own.yml", Yaml("http://api.test/x", $"\n    type: {mode}")));

        var inherited = await PrepareAsync(collection, "r.yml");
        var own = await PrepareAsync(collection, "own.yml");

        Assert.Equal([note.Replace(" auth.", " auth, set on the folder 'API'.", StringComparison.Ordinal)], inherited.Notes);
        Assert.Equal([note], own.Notes);
        Assert.DoesNotContain(own.Headers, h => h.Name == "Authorization");
    }

    [Fact]
    public async Task A_bru_collection_sends_the_same_auth_as_its_YAML_twin()
    {
        var yaml = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  auth:\n    type: apikey\n    key: X-Key\n    value: \"{{key}}\"\n    placement: header\n  variables:\n    - name: key\n      value: k1\n"),
            ("basic.yml", Yaml(Echo, "\n    type: basic\n    username: admin\n    password: \"{{key}}\"")),
            ("api/folder.yml", Folder("API", "\n    type: bearer\n    token: \"{{key}}-t\"")),
            ("api/bearer.yml", Yaml(Echo, "inherit")),
            ("key.yml", Yaml(Echo, "inherit")),
            ("query.yml", Yaml(Echo + "?a=1", "\n    type: apikey\n    key: k\n    value: v\n    placement: query")));
        var bru = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("collection.bru", "auth {\n  mode: apikey\n}\n\nauth:apikey {\n  key: X-Key\n  value: {{key}}\n  placement: header\n}\n\nvars:pre-request {\n  key: k1\n}\n"),
            ("basic.bru", $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: basic\n}}\n\nauth:basic {{\n  username: admin\n  password: {{{{key}}}}\n}}\n"),
            ("api/folder.bru", "meta {\n  name: API\n}\n\nauth {\n  mode: bearer\n}\n\nauth:bearer {\n  token: {{key}}-t\n}\n"),
            ("api/bearer.bru", $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: inherit\n}}\n"),
            ("key.bru", $"meta {{\n  name: r\n  type: http\n  seq: 2\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: inherit\n}}\n"),
            ("query.bru", $"meta {{\n  name: r\n  type: http\n  seq: 3\n}}\n\nget {{\n  url: {Echo}?a=1\n  body: none\n  auth: apikey\n}}\n\nauth:apikey {{\n  key: k\n  value: v\n  placement: queryparams\n}}\n"));

        foreach (var name in new[] { "basic", "bearer", "key", "query" })
        {
            var fromYaml = await PrepareAsync(yaml, name + ".yml");
            var fromBru = await PrepareAsync(bru, name + ".bru");
            Assert.True(fromYaml.SendsSameAs(fromBru), name);
            Assert.Equal(await SentAsync(fromYaml), await SentAsync(fromBru));
        }

        Assert.Equal(Basic("admin:k1"), (await PrepareAsync(bru, "basic.bru")).Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Equal("Bearer k1-t", (await PrepareAsync(bru, "bearer.bru")).Headers.Single(h => h.Name == "Authorization").Value);
        Assert.Equal("k1", (await PrepareAsync(bru, "key.bru")).Headers.Single(h => h.Name == "X-Key").Value);
        Assert.Equal(Echo + "?a=1&k=v", (await PrepareAsync(bru, "query.bru")).Url);
    }

    [Fact]
    public async Task A_bru_file_s_auth_details_are_read_as_Bruno_reads_them()
    {
        // @usebruno/lang 0.42.0: the last auth:<mode> block replaces the ones before it, a field is
        // the first pair with exactly its name (~token is another name), and a missing one is "".
        var collection = await CollectionAsync(
            ("bruno.json", BrunoJson),
            ("r.bru", $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: bearer\n}}\n\nauth:bearer {{\n  token: first-block\n}}\n\nauth:bearer {{\n  ~token: off\n  token: second\n  token: third\n}}\n\nauth:basic {{\n  username: not-the-mode\n}}\n"),
            ("empty-key.bru", $"meta {{\n  name: e\n  type: http\n  seq: 2\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: apikey\n}}\n\nauth:apikey {{\n  key: X-Empty\n  placement: header\n}}\n"),
            ("no-block.bru", $"meta {{\n  name: n\n  type: http\n  seq: 3\n}}\n\nget {{\n  url: {Echo}\n  body: none\n  auth: bearer\n}}\n"));

        var request = Find(collection, "r.bru");
        Assert.Equal(new CollectionAuth("bearer") { Token = "second" }, request.Auth);
        Assert.Equal("Bearer second", (await PrepareAsync(collection, "r.bru")).Headers.Single(h => h.Name == "Authorization").Value);

        // A .bru file's missing value is "", which is sent: only YAML's empty value is null.
        Assert.EndsWith("Accept: */*\r\nX-Empty: \r\n\r\n", await SentAsync(await PrepareAsync(collection, "empty-key.bru")), StringComparison.Ordinal);
        Assert.Equal("Bearer ", (await PrepareAsync(collection, "no-block.bru")).Headers.Single(h => h.Name == "Authorization").Value);
    }

    [Theory]
    // filestore: `value || null`, so false, 0, and "" are no value; anything else is its text.
    [InlineData("\"\"", null)]
    [InlineData("0", null)]
    [InlineData("false", null)]
    [InlineData("~", null)]
    [InlineData("\"0\"", "0")]
    [InlineData("1.50", "1.5")]
    [InlineData("true", "true")]
    public async Task A_YAML_token_is_read_as_filestore_reads_it(string written, string? token)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml("http://api.test/x", $"\n    type: bearer\n    token: {written}")));

        Assert.Equal(new CollectionAuth("bearer") { Token = token }, Find(collection, "r.yml").Auth);
    }

    [Fact]
    public async Task A_collection_tab_shows_the_auth_header_where_it_comes_from_and_the_inherited_header_it_replaces()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  headers:\n    - name: authorization\n      value: from-collection\n    - name: X-Other\n      value: o\n"),
            ("api/folder.yml", Folder("API", "\n    type: bearer\n    token: \"{{token}}\"")),
            ("api/bearer.yml", Yaml(Echo, "inherit")),
            ("basic.yml", Yaml(Echo, "\n    type: basic\n    username: admin\n    password: \"{{pw}}\"")),
            ("plain.yml", Yaml(Echo, "\n    type: basic\n    username: admin\n    password: secret")),
            ("query.yml", Yaml(Echo, "\n    type: apikey\n    key: k\n    value: v\n    placement: query")));

        var bearer = CollectionRequestPreparer.InheritedHeaders(collection, Find(collection, "bearer.yml"));

        Assert.Equal(new InheritedHeader("authorization", "from-collection", true, "Shop", true), bearer.Single(h => h.Value == "from-collection"));
        Assert.Equal(new InheritedHeader("Authorization", "Bearer {{token}}", true, "Bearer token auth, API", false) { IsAuth = true }, bearer.Single(h => h.IsAuth));
        Assert.False(bearer.Single(h => h.Name == "X-Other").Replaced);

        // Basic shows what's sent when it can, and the fields, references visible, when it can't yet.
        Assert.Equal("Basic base64(admin:{{pw}})", CollectionRequestPreparer.InheritedHeaders(collection, Find(collection, "basic.yml")).Single(h => h.IsAuth).Value);
        Assert.Equal(
            new InheritedHeader("Authorization", Basic("admin:secret"), true, "Basic auth", false) { IsAuth = true },
            CollectionRequestPreparer.InheritedHeaders(collection, Find(collection, "plain.yml")).Single(h => h.IsAuth));

        // A key in the query isn't a header: the note on the tab says where it goes.
        Assert.DoesNotContain(CollectionRequestPreparer.InheritedHeaders(collection, Find(collection, "query.yml")), h => h.IsAuth);
    }

    [Fact]
    public async Task Saving_a_tab_s_edits_keeps_the_auth_block_and_its_secret_exactly_as_written()
    {
        // Editing the request in a tab and saving it changes only what was edited; the auth block,
        // its token included, reads back exactly as it was (CollectionEditor's read-back check).
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Yaml(Echo, "\n    type: apikey\n    key: X-Key\n    value: \"{{key}}\"\n    placement: header")));
        var request = Find(collection, "r.yml");
        var content = CollectionRequestContent.Of(request) with { Method = "POST" };

        var saved = await CollectionEditor.SaveRequestAsync(request, content, new PhysicalFileSystem(), Token);

        Assert.True(saved.Succeeded, saved.Error);
        var text = await File.ReadAllTextAsync(request.Path, Token);
        Assert.Contains("  auth:\n    type: apikey\n    key: X-Key\n    value: \"{{key}}\"\n    placement: header\n", text, StringComparison.Ordinal);
    }
}
