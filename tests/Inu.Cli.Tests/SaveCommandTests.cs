using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>inu save</c> (M9, decision 91): a history entry saved into a collection sends what the entry
/// sent, byte for byte on the echo fixture; secrets are variables in the file, never values; and
/// every refusal says what to do instead.
/// </summary>
public sealed class SaveCommandTests(ServerFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoopbackServer Server => fixture.Server;

    /// <summary>A new collection with one empty folder, <c>api/</c>, and its root.</summary>
    private static string NewCollection(string folderHeaders = "")
    {
        var root = TempDirectory.CreateEmpty();
        File.WriteAllText(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Saved\n");
        Directory.CreateDirectory(Path.Join(root, "api"));
        if (folderHeaders.Length > 0)
        {
            File.WriteAllText(Path.Join(root, "api", "folder.yml"), "info:\n  name: API\n  type: folder\n\nrequest:\n  headers:\n" + folderHeaders);
        }

        return root;
    }

    /// <summary>Sends with <c>inu send</c>, saved to <paramref name="history"/>; the entry's id and what /echo received.</summary>
    private static async Task<(string Id, byte[] Echoed)> SendAsync(string history, params string[] args)
    {
        var sent = await (Cli.Piped with { HistoryDirectory = history }).RunAsync(["send", .. args]);
        Assert.True(sent.ExitCode == 0, sent.ToString());
        var listed = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("history", "--json");
        using var json = JsonDocument.Parse(listed.Stdout);
        // The list is oldest first: the entry just sent is the last.
        return (json.RootElement[json.RootElement.GetArrayLength() - 1].GetProperty("id").GetString()!, sent.StdoutBytes);
    }

    /// <summary>Opens the saved file's collection and sends the request in it as INU would, secrets set to <paramref name="variables"/>.</summary>
    private static async Task<byte[]> SendSavedAsync(string root, string file, Dictionary<string, string>? variables = null)
    {
        var opened = await CollectionFormats.OpenAsync(root, new PhysicalFileSystem(), Token);
        var collection = Assert.IsType<CollectionTree>(opened.Collection);
        var request = Find(collection.Root, file);
        // The secrets saved as variables are given as inu run's --env-var gives them (decision 123).
        var sources = new VariableSources { Overrides = [.. variables ?? []] };
        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, request, new PhysicalFileSystem(), sources, Token)).Request!;
        var spec = prepared.ToRequestSpec();
        var engine = new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System);
        var result = await engine.SendAsync(spec, prepared.Options, Token);
        return result.Response!.Body.ToArray();
    }

    private static CollectionRequest Find(CollectionFolder folder, string path) =>
        folder.Items.OfType<CollectionRequest>().FirstOrDefault(r => r.Path == path)
        ?? folder.Items.OfType<CollectionFolder>().Select(f => FindOrNull(f, path)).First(r => r is not null)!;

    private static CollectionRequest? FindOrNull(CollectionFolder folder, string path) =>
        folder.Items.OfType<CollectionRequest>().FirstOrDefault(r => r.Path == path)
        ?? folder.Items.OfType<CollectionFolder>().Select(f => FindOrNull(f, path)).FirstOrDefault(r => r is not null);

    public static TheoryData<string, string[]> Sends => new()
    {
        { "a plain GET", ["/echo"] },
        { "duplicate and mixed-case headers", ["-H", "x-dup: 1", "-H", "X-DUP: 2", "-H", "X-Mixed-Case: yes", "/echo"] },
        { "a form body", ["-d", "user=ada&next=%2Fhome+page", "/echo"] },
        { "a JSON body", ["-H", "Content-Type: application/json", "--data-binary", "{\n  \"name\": \"Ada\"\n}\n", "/echo"] },
        { "a GET with a body", ["-X", "GET", "-H", "Content-Type: text/plain", "--data-raw", "q=shiba\r\n", "/echo"] },
        { "Unicode in the query", ["/echo?名前=犬&q=ユーザー"] },
        { "a custom method and no Accept", ["-X", "PURGE", "-H", "Accept: application/json", "/echo"] },
        { "redirects followed, with a timeout", ["-L", "-m", "5", "/echo"] },
        { "Bruno's own Content-Type for XML", ["-H", "Content-Type: application/xml", "-d", "<a>\n  <b/>\n</a>\n\n", "/echo"] },
        // Sent without INU's defaults: saved with omitHeaders naming them (decision 122).
        { "no User-Agent", ["-H", "User-Agent:", "/echo"] },
        { "no Accept, and a header of its own", ["-H", "Accept:", "-H", "X-Trace: 7", "/echo"] },
        { "neither default, with a JSON body", ["-H", "User-Agent:", "-H", "Accept:", "-H", "Content-Type: application/json", "-d", "{\"ok\":true}", "/echo"] },
    };

    [Theory]
    [MemberData(nameof(Sends))]
    public async Task A_saved_entry_sends_exactly_what_the_entry_sent(string what, string[] args)
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, echoed) = await SendAsync(history, [.. args[..^1], Server.Url(args[^1])]);

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Saved request");

        Assert.True(saved.ExitCode == 0, $"{what}: {saved}");
        var file = Path.Join(root, "api", "Saved request.yml");
        Assert.Equal(file + "\n", saved.Stdout);
        Assert.True(saved.Stderr.Length == 0, $"{what}: nothing should differ, but: {saved.Stderr}");
        Assert.Equal(Encoding.UTF8.GetString(echoed), Encoding.UTF8.GetString(await SendSavedAsync(root, file)));
    }

    [Fact]
    public async Task An_entry_sent_to_IPv6_loopback_on_an_explicit_port_sends_the_same_request()
    {
        Assert.SkipUnless(Server.Ipv6Port is not null, "This machine can't bind [::1]; GitHub's runners can.");
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, echoed) = await SendAsync(history, $"http://[::1]:{Server.Ipv6Port}/echo?q=犬");

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/IPv6");

        Assert.True(saved.ExitCode == 0 && saved.StderrBytes.Length == 0, saved.ToString());
        Assert.Contains($"  url: http://[::1]:{Server.Ipv6Port}/echo?q=犬\n", await File.ReadAllTextAsync(Path.Join(root, "api", "IPv6.yml"), Token), StringComparison.Ordinal);
        Assert.Equal(echoed, await SendSavedAsync(root, Path.Join(root, "api", "IPv6.yml")));
    }

    [Fact]
    public async Task A_full_disk_is_reported_and_leaves_nothing_behind()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, _) = await SendAsync(history, Server.Url("/echo"));

        var run = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root, FileSystem = new FullDiskFileSystem() }).RunAsync("save", id, "--to", "api/Full");

        Assert.Equal(1, run.ExitCode);
        Assert.StartsWith($"inu: couldn't write {Path.Join(root, "api", "Full.yml")}: ", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(["opencollection.yml"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Ctrl_C_ends_it_with_130_and_writes_nothing()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, _) = await SendAsync(history, Server.Url("/echo"));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var run = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync(cancelled.Token, "save", id, "--to", "api/Cancelled");

        Assert.Equal(130, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(["opencollection.yml"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Secret_headers_are_saved_as_variables_and_never_as_their_values()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, echoed) = await SendAsync(
            history, "-u", "admin:hunter2", "-H", "Cookie: session=s3cr3t", "-H", "cookie: second=t0k3n", "-H", "Proxy-Authorization: Basic cHJveHk6cGFzcw==", Server.Url("/echo"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Secret");

        Assert.Equal(0, saved.ExitCode);
        var bytes = await File.ReadAllBytesAsync(Path.Join(root, "api", "Secret.yml"), Token);
        var text = Encoding.UTF8.GetString(bytes);
        foreach (var secret in new[] { "hunter2", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:hunter2")), "s3cr3t", "t0k3n", "cHJveHk6cGFzcw" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, saved.Stdout + saved.Stderr, StringComparison.Ordinal);
        }

        Assert.Contains("value: \"{{authorization}}\"", text, StringComparison.Ordinal);
        Assert.Contains("value: \"{{cookie}}\"", text, StringComparison.Ordinal);
        Assert.Contains("value: \"{{cookie2}}\"", text, StringComparison.Ordinal);
        Assert.Contains("value: \"{{proxyAuthorization}}\"", text, StringComparison.Ordinal);
        Assert.Equal(
            [
                "inu: note: Authorization is saved as {{authorization}}, not its value. Set authorization in an environment to send it.",
                "inu: note: Cookie is saved as {{cookie}}, not its value. Set cookie in an environment to send it.",
                "inu: note: cookie is saved as {{cookie2}}, not its value. Set cookie2 in an environment to send it.",
                "inu: note: Proxy-Authorization is saved as {{proxyAuthorization}}, not its value. Set proxyAuthorization in an environment to send it.",
            ],
            saved.Stderr.TrimEnd('\n').Split('\n'));

        // With each variable set to the value that was sent, the saved request is the same request.
        var variables = new Dictionary<string, string>
        {
            ["authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:hunter2")),
            ["cookie"] = "session=s3cr3t",
            ["cookie2"] = "second=t0k3n",
            ["proxyAuthorization"] = "Basic cHJveHk6cGFzcw==",
        };
        Assert.Equal(Encoding.UTF8.GetString(echoed), Encoding.UTF8.GetString(await SendSavedAsync(root, Path.Join(root, "api", "Secret.yml"), variables)));
    }

    [Fact]
    public async Task What_a_collection_request_can_t_keep_is_listed_by_header_name()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection("    - name: X-Team\n      value: payments\n");
        var (id, _) = await SendAsync(history, "-H", "X-Tight:1", "-H", "User-Agent:", "-k", "-X", "POST", "-L", Server.Url("/echo"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Differs");

        Assert.Equal(0, saved.ExitCode);
        Assert.Equal(
            [
                "inu: note: It was sent accepting an invalid TLS certificate (-k). A collection request can't say that; Bruno sets it for the whole app.",
                "inu: note: It followed redirects keeping its -X method on every hop, as curl does. A collection request follows them as a browser does: a 303, or a 301 or 302 after a body, becomes a GET.",
                "inu: note: It also sends X-Team, which its folder or the collection gives every request in it.",
                "inu: note: X-Tight was sent with other spacing after the colon, as typed. A collection file can't keep that, so it goes as 'Name: value'.",
            ],
            saved.Stderr.TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task A_body_sent_with_d_s_form_Content_Type_that_isn_t_a_form_keeps_Content_Length_following_the_body()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, echoed) = await SendAsync(history, "-d", "{\"name\":\"Ada\"}", Server.Url("/echo"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Not a form");

        Assert.Equal(0, saved.ExitCode);
        var file = Path.Join(root, "api", "Not a form.yml");
        var text = await File.ReadAllTextAsync(file, Token);
        Assert.DoesNotContain("Content-Length", text, StringComparison.Ordinal);
        Assert.Contains("    - name: Content-Type\n      value: application/x-www-form-urlencoded\n  body:\n    type: text\n    data: '{\"name\":\"Ada\"}'\n", text, StringComparison.Ordinal);
        Assert.Equal("inu: note: Its headers go in a different order: Host, User-Agent, Accept, Content-Type, Content-Length.\n", saved.Stderr);

        // The same lines, Content-Type before Content-Length, and the same body.
        var sent = Encoding.UTF8.GetString(echoed).Split("\r\n");
        var now = Encoding.UTF8.GetString(await SendSavedAsync(root, file)).Split("\r\n");
        Assert.Equal(sent.Order(StringComparer.Ordinal), now.Order(StringComparer.Ordinal));
        Assert.Equal(sent[^1], now[^1]);
    }

    [Theory]
    [InlineData("as Bruno builds it", "{\"query\":\"query GetUser($id: ID!) { user(id: $id) { name } }\",\"variables\":{\"id\":\"1\"}}", "")]
    [InlineData(
        "spaced, variables first",
        "{ \"variables\": { \"id\": \"1\" },\n  \"query\": \"query GetUser($id: ID!) { user(id: $id) { name } }\" }",
        "inu: note: It's saved as a GraphQL request, which Bruno sends as {\"query\": …, \"variables\": …} written its own way. The body sent had the same query and variables, but its spacing, order, or escapes differ, so the bytes differ.\n")]
    public async Task A_GraphQL_body_sent_with_d_is_saved_as_a_GraphQL_request_with_the_query_and_variables_it_sent(string what, string body, string stderr)
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, echoed) = await SendAsync(history, "-H", "Content-Type: application/json", "-d", body, Server.Url("/echo/graphql"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Get user");

        Assert.True(saved.ExitCode == 0, $"{what}: {saved}");
        Assert.Equal(stderr, saved.Stderr);
        var file = Path.Join(root, "api", "Get user.yml");
        var text = await File.ReadAllTextAsync(file, Token);
        Assert.StartsWith("info:\n  name: Get user\n  type: graphql\n", text, StringComparison.Ordinal);
        var collection = (await CollectionFormats.OpenAsync(root, new PhysicalFileSystem(), Token)).Collection!;
        var request = Find(collection.Root, file);
        Assert.Equal(CollectionRequestKind.GraphQL, request.Kind);
        Assert.Equal("query GetUser($id: ID!) { user(id: $id) { name } }", request.Body.GraphQLQuery);
        Assert.Equal("{\"id\":\"1\"}", request.Body.GraphQLVariables.Replace(" ", "", StringComparison.Ordinal));

        // The same head, and a body holding the same query and variables, as Bruno builds it.
        var sent = Encoding.UTF8.GetString(echoed);
        var now = Encoding.UTF8.GetString(await SendSavedAsync(root, file));
        Assert.Equal("{\"query\":\"query GetUser($id: ID!) { user(id: $id) { name } }\",\"variables\":{\"id\":\"1\"}}", now[(now.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
        Assert.Equal(Head(sent).Where(l => !l.StartsWith("Content-Length:", StringComparison.Ordinal)), Head(now).Where(l => !l.StartsWith("Content-Length:", StringComparison.Ordinal)));

        static string[] Head(string echoed) => echoed[..echoed.IndexOf("\r\n\r\n", StringComparison.Ordinal)].Split("\r\n");
    }

    [Fact]
    public async Task The_new_request_goes_after_the_folder_s_last_one_and_nothing_else_in_the_collection_changes()
    {
        var history = TempDirectory.CreateEmpty();
        var root = TempDirectory.CreateEmpty();
        CopyDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "bruno", "orders-api"), root);
        var before = Snapshot(root);
        var (id, _) = await SendAsync(history, Server.Url("/echo"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = TempDirectory.CreateEmpty() }).RunAsync("save", id, "--to", Path.Join(root, "users", "Echo.yml"));

        Assert.True(saved.ExitCode == 0, saved.ToString());
        var after = Snapshot(root);
        var added = Path.Join(root, "users", "Echo.yml");
        Assert.Equal(before, after.Where(f => f.Key != added).ToDictionary());
        Assert.StartsWith("info:\n  name: Echo\n  type: http\n  seq: 4\n\nhttp:\n", await File.ReadAllTextAsync(added, Token), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.Join(root, "users"), "*.tmp"));
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var directory in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Join(to, Path.GetRelativePath(from, directory)));
        }

        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Join(to, Path.GetRelativePath(from, file)));
        }
    }

    private static Dictionary<string, string> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => Convert.ToHexString(File.ReadAllBytes(f)));

    [Fact]
    public async Task Saving_never_replaces_a_request_that_is_already_there()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var (id, _) = await SendAsync(history, Server.Url("/echo"));
        var cli = Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root };
        Assert.Equal(0, (await cli.RunAsync("save", id, "--to", "api/Once")).ExitCode);
        var first = await File.ReadAllBytesAsync(Path.Join(root, "api", "Once.yml"), Token);

        var again = await cli.RunAsync("save", id, "--to", "api/Once");

        Assert.Equal(1, again.ExitCode);
        Assert.Equal($"inu: {Path.Join(root, "api", "Once.yml")} already exists, and saving never replaces a request. Choose another name.\n", again.Stderr);
        Assert.Equal(first, await File.ReadAllBytesAsync(Path.Join(root, "api", "Once.yml"), Token));
    }

    public static TheoryData<string, byte[], string[], string> NonTextBodies => new()
    {
        { "a PNG", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0xFF], ["-H", "Content-Type: image/png"], "data/Binary.png" },
        { "gzip sent as JSON", [0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0xE9], ["-H", "Content-Type: application/json"], "data/Binary.bin" },
        { "Latin-1 text", Encoding.Latin1.GetBytes("café crème"), ["-H", "Content-Type: text/plain; charset=iso-8859-1"], "data/Binary.txt" },
        { "Shift_JIS text", [0x8C, 0xA2, 0x20, 0x82, 0xCD, 0x8C, 0xA2], ["-H", "Content-Type: text/plain; charset=shift_jis"], "data/Binary.txt" },
        { "curl's form type", [0xFF, 0x00, 0x7F], [], "data/Binary.bin" },
        { "a GET with a body", [0xC3, 0x28], ["-X", "GET", "-H", "Content-Type: application/octet-stream"], "data/Binary.bin" },
    };

    [Theory]
    [MemberData(nameof(NonTextBodies))]
    public async Task A_body_that_isn_t_text_is_saved_under_data_and_sends_exactly_what_the_entry_sent(string what, byte[] body, string[] args, string dataFile)
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var bodyFile = Path.Join(TempDirectory.CreateEmpty(), "body.bin");
        await File.WriteAllBytesAsync(bodyFile, body, Token);
        var (id, echoed) = await SendAsync(history, [.. args, "--data-binary", "@" + bodyFile, Server.Url("/echo")]);

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Binary");

        Assert.True(saved.ExitCode == 0, $"{what}: {saved}");
        Assert.Equal(Path.Join(root, "api", "Binary.yml") + "\n", saved.Stdout);
        Assert.Equal($"inu: note: Its body isn't UTF-8 text, so its {body.Length} bytes are saved as {dataFile}, from the collection's root, and the request sends that file.\n", saved.Stderr);
        Assert.Equal(body, await File.ReadAllBytesAsync(Path.Join(root, dataFile), Token));
        Assert.Contains($"    type: file\n    data:\n      - filePath: {dataFile}\n", await File.ReadAllTextAsync(Path.Join(root, "api", "Binary.yml"), Token), StringComparison.Ordinal);
        Assert.Equal(echoed, await SendSavedAsync(root, Path.Join(root, "api", "Binary.yml")));
    }

    [Fact]
    public async Task Two_entries_saved_under_one_name_each_send_their_own_body()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        Directory.CreateDirectory(Path.Join(root, "v2"));
        var sends = new List<(string Id, byte[] Echoed)>();
        foreach (var body in new byte[][] { [0x89, 0x50, 0x4E, 0x47, 0xFF], [0x89, 0x50, 0x4E, 0x47, 0xFE, 0x00] })
        {
            var file = Path.Join(TempDirectory.CreateEmpty(), "avatar.png");
            await File.WriteAllBytesAsync(file, body, Token);
            sends.Add(await SendAsync(history, "-H", "Content-Type: image/png", "--data-binary", "@" + file, Server.Url("/echo")));
        }

        var cli = Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root };
        var first = await cli.RunAsync("save", sends[0].Id, "--to", "api/Avatar");
        var second = await cli.RunAsync("save", sends[1].Id, "--to", "v2/Avatar");

        Assert.True(first.ExitCode == 0 && second.ExitCode == 0, $"{first}\n{second}");
        Assert.EndsWith("saved as data/Avatar 2.png, from the collection's root, and the request sends that file.\n", second.Stderr, StringComparison.Ordinal);
        Assert.Equal(sends[0].Echoed, await SendSavedAsync(root, Path.Join(root, "api", "Avatar.yml")));
        Assert.Equal(sends[1].Echoed, await SendSavedAsync(root, Path.Join(root, "v2", "Avatar.yml")));
    }

    [Fact]
    public async Task A_body_that_isn_t_text_on_a_full_disk_is_reported_and_leaves_no_data_folder_behind()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var bodyFile = Path.Join(TempDirectory.CreateEmpty(), "body.bin");
        await File.WriteAllBytesAsync(bodyFile, [0xFF, 0x00], Token);
        var (id, _) = await SendAsync(history, "--data-binary", "@" + bodyFile, Server.Url("/echo"));

        var run = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root, FileSystem = new FullDiskFileSystem() }).RunAsync("save", id, "--to", "api/Full");

        Assert.Equal(1, run.ExitCode);
        Assert.StartsWith($"inu: couldn't write {Path.Join(root, "data", "Full.bin")}, the request's body: ", run.Stderr, StringComparison.Ordinal);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(["opencollection.yml"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Join(root, "data")));
    }

    [Fact]
    public async Task A_body_history_cut_short_is_refused_and_nothing_is_written()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var cut = await store.SaveAsync(
            new HistoryRecord
            {
                Request = new RequestSpec("POST", Server.Url("/echo"), [], new byte[(8 * 1024 * 1024) + 1]),
                Options = SendOptions.Default,
                Result = new SendResult(SendOutcome.ConnectFailed, [], "refused"),
                StartedAt = DateTimeOffset.UnixEpoch,
                Source = HistorySource.Cli,
            },
            Token);

        var truncated = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", cut.Id!, "--to", "api/Cut");

        Assert.Equal(1, truncated.ExitCode);
        Assert.Contains("was over 8 MB, and history kept only its first 8 MB", truncated.Stderr, StringComparison.Ordinal);
        Assert.Equal(["opencollection.yml"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    public static TheoryData<string[], string> UsageErrors => new()
    {
        { ["save"], "inu: 'inu save' needs the id of the entry to save, as 'inu history' lists it: inu save <id> --to <collection>/<folder>/<name>.\n" },
        { ["save", "0123abcd"], "inu: 'inu save' needs to know where the request goes: add --to <collection>/<folder>/<name>.\n" },
        { ["save", "0123abcd", "--to"], "inu: --to needs the request's place: --to <collection>/<folder>/<name>.\n" },
        { ["save", "0123abcd", "--to", "a", "--to=b"], "inu: --to is given twice. Save to one place at a time.\n" },
        { ["save", "0123abcd", "--into", "a"], "inu: 'inu save' has no option '--into'. It takes a history id and --to <collection>/<folder>/<name>; run 'inu save --help' for more.\n" },
        { ["save", "0123abcd", "89abcdef", "--to", "a"], "inu: 'inu save' saves one entry at a time; got '0123abcd' and '89abcdef'. Run it once for each.\n" },
        { ["save", "zzz", "--to", "a"], "inu: 'zzz' isn't a history id. Ids are 8 characters of 0-9 and a-f, as 'inu history' lists them.\n" },
        { ["save", "0123ABCD", "--to", "a"], "inu: there is no history entry '0123abcd'. Run 'inu history' to see the ids.\n" },
    };

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public async Task Usage_errors_say_what_to_type_instead(string[] args, string stderr)
    {
        var run = await CliRun.OfAsync(args);

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(stderr, run.Stderr);
    }

    [Fact]
    public async Task Places_that_aren_t_a_folder_in_a_collection_are_refused_with_what_to_do()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewCollection();
        Directory.CreateDirectory(Path.Join(root, "environments"));
        var outside = TempDirectory.CreateEmpty();
        var (id, _) = await SendAsync(history, Server.Url("/echo"));
        var cli = Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root };

        var notCollection = await cli.RunAsync("save", id, "--to", Path.Join(outside, "Name"));
        var noFolder = await cli.RunAsync("save", id, "--to", "missing/Name");
        var ignored = await cli.RunAsync("save", id, "--to", "environments/Name");
        var folderFile = await cli.RunAsync("save", id, "--to", "api/folder");
        var badName = await cli.RunAsync("save", id, "--to", "api/a:b");
        var device = await cli.RunAsync("save", id, "--to", "api/CON.yml");
        var trailingDot = await cli.RunAsync("save", id, "--to", "api/name.");
        var trailingSpace = await cli.RunAsync("save", id, "--to", "api/name ");
        var noName = await cli.RunAsync("save", id, "--to", "api/");

        Assert.Equal($"inu: {outside} isn't in a Bruno collection: neither it nor a folder above it has an opencollection.yml or a bruno.json. Give the request's place as <collection>/<folder>/<name>.\n", notCollection.Stderr);
        Assert.Equal($"inu: there's no folder missing in the collection 'Saved' ({root}). Create it first (in Bruno, or as a new directory), or choose a folder that exists.\n", noFolder.Stderr);
        Assert.Equal($"inu: Bruno doesn't read requests from {Path.Join(root, "environments")}: it skips environments/, node_modules, .git, and the folders the collection's opencollection.yml ignores. Choose another folder.\n", ignored.Stderr);
        Assert.Equal("inu: a request can't be called 'folder': Bruno reads folder.yml as the folder's or collection's own settings. Choose another name.\n", folderFile.Stderr);
        Assert.Equal("inu: 'a:b' can't be a file name everywhere INU runs. Choose a name without < > : \" / \\ | ? * or control characters.\n", badName.Stderr);
        Assert.Equal("inu: 'CON' is a device name on Windows and can't be a file there. Choose another name.\n", device.Stderr);
        Assert.Equal("inu: 'name.' ends with a dot or a space, which Windows takes off file names. Choose a name without one.\n", trailingDot.Stderr);
        Assert.Equal("inu: 'name ' ends with a dot or a space, which Windows takes off file names. Choose a name without one.\n", trailingSpace.Stderr);
        Assert.Equal("inu: the request needs a name: give its place as <collection>/<folder>/<name>.\n", noName.Stderr);
        Assert.All(new[] { notCollection, noFolder, ignored, folderFile, badName, device, trailingDot, trailingSpace, noName }, r => Assert.Equal(1, r.ExitCode));
        Assert.Equal(["opencollection.yml"], Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    /// <summary>A new .bru collection (decision 121) with one empty folder, <c>api/</c>, and its root.</summary>
    private static string NewBruCollection()
    {
        var root = TempDirectory.CreateEmpty();
        File.WriteAllText(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Classic\",\n  \"type\": \"collection\"\n}\n");
        Directory.CreateDirectory(Path.Join(root, "api"));
        return root;
    }

    [Theory]
    [MemberData(nameof(Sends))]
    public async Task A_saved_entry_sends_exactly_what_the_entry_sent_from_a_bru_collection_too(string what, string[] args)
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewBruCollection();
        var (id, echoed) = await SendAsync(history, [.. args[..^1], Server.Url(args[^1])]);

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Saved request");

        Assert.True(saved.ExitCode == 0, $"{what}: {saved}");
        var file = Path.Join(root, "api", "Saved request.bru");
        Assert.Equal(file + "\n", saved.Stdout);
        Assert.StartsWith("meta {\n  name: Saved request\n  type: http\n  seq: 1\n}\n\n", await File.ReadAllTextAsync(file, Token), StringComparison.Ordinal);

        // A .bru text block keeps only LF, so the body sent with CR LF is kept in a file of its own.
        Assert.Equal(
            what == "a GET with a body"
                ? "inu: note: Its body is text a .bru file can't keep exactly (its CR line breaks would be LF), so its 9 bytes are saved as data/Saved request.txt, from the collection's root, and the request sends that file.\n"
                : "",
            saved.Stderr);
        Assert.Equal(Encoding.UTF8.GetString(echoed), Encoding.UTF8.GetString(await SendSavedAsync(root, file)));
    }

    [Fact]
    public async Task Secret_headers_are_saved_as_variables_in_a_bru_file_too()
    {
        var history = TempDirectory.CreateEmpty();
        var root = NewBruCollection();
        var (id, echoed) = await SendAsync(history, "-u", "admin:hunter2", "-H", "Cookie: session=s3cr3t", Server.Url("/echo"));

        var saved = await (Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root }).RunAsync("save", id, "--to", "api/Secret.bru");

        Assert.Equal(0, saved.ExitCode);
        var text = await File.ReadAllTextAsync(Path.Join(root, "api", "Secret.bru"), Token);
        foreach (var secret in new[] { "hunter2", Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:hunter2")), "s3cr3t" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, saved.Stdout + saved.Stderr, StringComparison.Ordinal);
        }

        Assert.Contains("\n  Authorization: {{authorization}}\n", text, StringComparison.Ordinal);
        Assert.Contains("\n  Cookie: {{cookie}}\n", text, StringComparison.Ordinal);
        var variables = new Dictionary<string, string>
        {
            ["authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:hunter2")),
            ["cookie"] = "session=s3cr3t",
        };
        Assert.Equal(Encoding.UTF8.GetString(echoed), Encoding.UTF8.GetString(await SendSavedAsync(root, Path.Join(root, "api", "Secret.bru"), variables)));
    }

    [Fact]
    public async Task Help_shows_the_shape_of_the_command()
    {
        var run = await CliRun.OfAsync("save", "--help");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("Usage: inu save <id> --to <collection>/<folder>/<name>\n", run.Stdout, StringComparison.Ordinal);
    }
}
