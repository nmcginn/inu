using System.Text;
using System.Text.Json;
using Inu.Core;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// M11's first slice in the CLI (decisions 130, 131): <c>--bearer</c>, and curl's own
/// <c>--oauth2-bearer</c>, on <c>inu send</c>; a collection request's Basic, Bearer, and API key auth
/// on <c>inu run</c>; and <c>--json-result</c> leaving every one of their secrets out, while
/// history keeps the request exactly as sent (decision 51).
/// </summary>
public sealed class AuthTests(ServerFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoopbackServer Server => fixture.Server;

    private string Authority => $"127.0.0.1:{Server.HttpPort}";

    private static string Ua => $"inu/{ProductInfo.Version}";

    [Theory]
    [InlineData("--bearer")]
    [InlineData("--oauth2-bearer")]
    public async Task A_bearer_token_goes_between_host_and_user_agent_as_minus_u_s_header_does(string option)
    {
        var run = await CliRun.OfAsync("send", option, "eyJ.t0k=en", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nAuthorization: Bearer eyJ.t0k=en\r\nUser-Agent: {Ua}\r\nAccept: */*\r\n\r\n", run.Stdout);
        Assert.Equal("", run.Stderr);
    }

    [Fact]
    public async Task A_header_of_your_own_replaces_the_bearer_token_in_its_place_as_it_does_minus_u_s()
    {
        var run = await CliRun.OfAsync("send", "--bearer", "unused", "-H", "authorization: Token mine", "-H", "X-After: 1", Server.Url("/echo"));

        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nauthorization: Token mine\r\nX-After: 1\r\n\r\n", run.Stdout);
    }

    [Fact]
    public async Task The_last_bearer_token_given_is_sent_as_curl_takes_the_last()
    {
        var run = await CliRun.OfAsync("send", "--bearer", "first", "--oauth2-bearer", "second", Server.Url("/echo"));

        Assert.Contains("\r\nAuthorization: Bearer second\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("first", run.Stdout, StringComparison.Ordinal);
    }

    public static TheoryData<string[], string> Refusals => new()
    {
        { ["send", "-u", "admin:hunter2", "--bearer", "s3cr3t", "http://127.0.0.1:9/"], "inu: -u and --bearer both set the Authorization header. Give one: -u user:password for Basic auth, or --bearer <token> for a Bearer token.\n" },
        { ["send", "--oauth2-bearer", "s3cr3t", "-u", "admin:hunter2", "http://127.0.0.1:9/"], "inu: -u and --oauth2-bearer both set the Authorization header. Give one: -u user:password for Basic auth, or --oauth2-bearer <token> for a Bearer token.\n" },
        { ["send", "--bearer", "", "http://127.0.0.1:9/"], "inu: --bearer needs a token, such as --bearer eyJhbGciOi…; it was given an empty one.\n" },
        { ["send", "http://127.0.0.1:9/", "--bearer"], "inu: --bearer needs a token, such as --bearer eyJhbGciOi…\n" },
        { ["send", "--bearer=s3cr3t", "http://127.0.0.1:9/"], "inu: --bearer=<value> isn't understood: like curl, inu takes an option's value as the next argument. Write --bearer <token>.\n" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_bearer_token_that_can_t_be_sent_as_meant_is_a_usage_error_that_never_echoes_it(string[] args, string stderr)
    {
        var run = await CliRun.OfAsync(args);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(stderr, run.Stderr);
        Assert.DoesNotContain("s3cr3t", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bearer_token_with_a_line_break_is_refused_before_anything_is_sent()
    {
        var run = await CliRun.OfAsync("send", "--bearer", "t\r\nX-Injected: 1", Server.Url("/echo"));

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("The value of the Authorization header contains a line break or NUL", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_result_leaves_the_bearer_token_out_and_history_keeps_it_as_sent()
    {
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { HistoryDirectory = history };

        var run = await cli.RunAsync("send", "--json-result", "--bearer", "s3cr3t-token", Server.Url("/echo"));

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("s3cr3t-token", run.Stdout + run.Stderr, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(run.StdoutBytes);
        var header = json.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("headers").EnumerateArray()
            .Single(h => h.GetProperty("name").GetString() == "Authorization");
        Assert.True(header.GetProperty("redacted").GetBoolean());
        var entry = await LatestAsync(cli, history);
        Assert.Contains(new HttpHeader("Authorization", "Bearer s3cr3t-token"), entry.Request.Headers);
    }

    [Fact]
    public async Task Inu_run_refuses_a_bearer_token_because_the_request_s_auth_is_its_file_s()
    {
        var root = Collection(("r.yml", Request(Server.Url("/echo"), "none")));

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "r.yml", "--oauth2-bearer", "s3cr3t");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: --oauth2-bearer doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.\n", run.Stderr);
    }

    [Fact]
    public async Task Inu_run_sends_the_folder_s_bearer_token_with_the_environment_s_secret_filled_in_and_says_nothing()
    {
        var root = Collection(
            ("environments/local.yml", "name: local\nvariables:\n  - secret: true\n    name: token\n"),
            ("users/folder.yml", "info:\n  name: Users\n  type: folder\nrequest:\n  auth:\n    type: bearer\n    token: \"{{token}}\"\n"),
            ("users/get.yml", Request(Server.Url("/echo"), "inherit")));

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/get.yml", "--env", "local", "--env-var", "token=s3cr3t-value");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nAuthorization: Bearer s3cr3t-value\r\n\r\n", run.Stdout);
        Assert.Equal("", run.Stderr);
    }

    [Fact]
    public async Task Inu_run_with_an_API_key_in_a_header_leaves_its_value_out_of_json_result_and_stderr_and_history_keeps_it()
    {
        var history = TempDirectory.CreateEmpty();
        var root = Collection(("r.yml", Request(Server.Url("/echo"), "\n    type: apikey\n    key: X-Api-Key\n    value: s3cr3t-key\n    placement: header")));
        var cli = Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history };

        var plain = await cli.RunAsync("run", "r.yml");
        var json = await cli.RunAsync("run", "r.yml", "--json-result", "-i");
        var verbose = await cli.RunAsync("run", "r.yml", "-v", "--no-save");

        Assert.Contains("\r\nX-Api-Key: s3cr3t-key\r\n", plain.Stdout, StringComparison.Ordinal);
        Assert.Equal("", plain.Stderr);
        Assert.DoesNotContain("s3cr3t-key", json.Stdout + json.Stderr, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json.StdoutBytes);
        var header = document.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("headers").EnumerateArray()
            .Single(h => h.GetProperty("name").GetString() == "X-Api-Key");
        Assert.True(header.GetProperty("redacted").GetBoolean());
        Assert.False(header.TryGetProperty("value", out _));

        // -v asks to see the request as sent, secrets included (CLAUDE.md's one exception).
        Assert.Contains("> X-Api-Key: s3cr3t-key", verbose.Stderr, StringComparison.Ordinal);
        Assert.Contains(new HttpHeader("X-Api-Key", "s3cr3t-key"), (await LatestAsync(cli, history)).Request.Headers);
    }

    [Fact]
    public async Task Inu_run_with_an_API_key_in_the_query_sends_it_and_json_result_writes_the_url_without_its_value()
    {
        var history = TempDirectory.CreateEmpty();
        var root = Collection(("r.yml", Request(Server.Url("/echo") + "?a=1&b=%20", "\n    type: apikey\n    key: api key\n    value: s3cr3t/key\n    placement: query")));
        var cli = Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history };

        var plain = await cli.RunAsync("run", "r.yml");
        var json = await cli.RunAsync("run", "r.yml", "--json-result");

        Assert.StartsWith("GET /echo?a=1&b=%20&api+key=s3cr3t%2Fkey HTTP/1.1\r\n", plain.Stdout, StringComparison.Ordinal);
        Assert.Equal("inu: warning: Its API key auth adds api key to the URL's query when it's sent, as Bruno does.\n", plain.Stderr);
        Assert.DoesNotContain("s3cr3t", json.Stdout + json.Stderr, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json.StdoutBytes);
        Assert.Equal(Server.Url("/echo") + "?a=1&b=%20&api+key=<redacted>", document.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("url").GetString());
        Assert.Equal(Server.Url("/echo") + "?a=1&b=%20&api+key=s3cr3t%2Fkey", (await LatestAsync(cli, history)).Request.Url);
    }

    [Fact]
    public async Task Inu_run_sends_basic_auth_from_a_bru_collection_as_Bruno_encodes_it()
    {
        var root = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n", Token);
        await File.WriteAllTextAsync(Path.Join(root, "r.bru"), $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {Server.Url("/echo")}\n  body: none\n  auth: basic\n}}\n\nauth:basic {{\n  username: admin\n  password: pä:ss\n}}\n", Token);

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "r.bru");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains($"\r\nAuthorization: Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:pä:ss"))}\r\n", run.Stdout, StringComparison.Ordinal);
    }

    private static string Request(string url, string auth) =>
        $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{url}\"\n  auth:{(auth.StartsWith('\n') ? auth : " " + auth)}\n";

    private static string Collection(params (string Path, string Text)[] files)
    {
        var root = TempDirectory.CreateEmpty();
        File.WriteAllText(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n");
        foreach (var (path, text) in files)
        {
            var full = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        return root;
    }

    private static async Task<HistoryEntry> LatestAsync(Cli cli, string history)
    {
        var listed = await cli.RunAsync("history", "--json");
        using var json = JsonDocument.Parse(listed.Stdout);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        return (await store.GetAsync(json.RootElement[0].GetProperty("id").GetString()!, Token)).Entry!;
    }
}
