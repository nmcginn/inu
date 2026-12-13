using System.Text.Json;
using Inu.Core;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Testing;
using Microsoft.Data.Sqlite;

namespace Inu.Cli.Tests;

/// <summary>
/// M11b in the CLI (decision 133): <c>inu run</c> gets a collection request's OAuth 2.0
/// client-credentials token from a fake token endpoint on loopback, keeps it in INU's database for
/// the next run, and sends the request with it; the token never reaches stderr (without
/// <c>-v</c>) or <c>--json-result</c>, while history keeps the request as sent (decision 51).
/// </summary>
public sealed class OAuth2Tests(ServerFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoopbackServer Server => fixture.Server;

    private string Authority => $"127.0.0.1:{Server.HttpPort}";

    private static string Ua => $"inu/{ProductInfo.Version}";

    private static string OAuth2(string tokenUrl, string placement = "header: Bearer", string credentials = "basic_auth_header", string settings = "") =>
        $"\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{tokenUrl}\"\n    credentials:\n      clientId: shop\n      clientSecret: \"{{{{secret}}}}\"\n      placement: {credentials}\n    scope: orders:read\n    tokenConfig:\n      placement:\n        {placement}{settings}";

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

    /// <summary>A collection whose Users folder gets a token from <paramref name="endpoint"/>, and a request in it that the echo route answers.</summary>
    private string Shop(FakeTokenEndpoint endpoint, string placement = "header: Bearer", string settings = "", string query = "") => Collection(
        ("environments/local.yml", "name: local\nvariables:\n  - secret: true\n    name: secret\n"),
        ("users/folder.yml", $"info:\n  name: Users\n  type: folder\nrequest:\n  auth:{OAuth2(endpoint.Url, placement, settings: settings)}\n"),
        ("users/get.yml", Request(Server.Url("/echo" + query), "inherit")));

    private static string[] Run(params string[] more) => ["run", "users/get.yml", "--env", "local", "--env-var", "secret=s3cr3t-client", .. more];

    [Fact]
    public async Task Inu_run_asks_for_a_token_sends_the_request_with_it_and_says_nothing()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint) };

        var run = await cli.RunAsync(Run());

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nAuthorization: Bearer tok-1\r\n\r\n", run.Stdout);
        Assert.Equal("", run.Stderr);
        var basic = Convert.ToBase64String("shop:s3cr3t-client"u8.ToArray());
        const string body = "grant_type=client_credentials&scope=orders%3Aread";
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/json\r\nAuthorization: Basic {basic}\r\nContent-Length: {body.Length}\r\n\r\n{body}",
            endpoint.Requests.Single());
    }

    [Fact]
    public async Task The_token_is_kept_in_INU_s_database_and_reused_by_the_next_run_until_it_expires()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var history = TempDirectory.CreateEmpty();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint), HistoryDirectory = history, Time = clock };

        var first = await cli.RunAsync(Run());
        var second = await cli.RunAsync(Run());
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        var third = await cli.RunAsync(Run());

        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", second.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer tok-2\r\n", third.Stdout, StringComparison.Ordinal);
        Assert.Equal(2, endpoint.Count);

        // Kept as received, beside history and the settings, and nowhere else (decision 133).
        await using var connection = new SqliteConnection($"Data Source={Path.Join(history, "history.db")};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Token);
        await using var select = connection.CreateCommand();
        select.CommandText = "SELECT token_url, client_id, scope, access_token, expires_at_ms FROM oauth2_tokens";
        await using var reader = await select.ExecuteReaderAsync(Token);
        Assert.True(await reader.ReadAsync(Token));
        Assert.Equal((endpoint.Url, "shop", "orders:read", "tok-2"), (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        Assert.Equal(clock.GetUtcNow().AddHours(1).ToUnixTimeMilliseconds(), reader.GetInt64(4));
        Assert.False(await reader.ReadAsync(Token));
    }

    [Fact]
    public async Task Neither_the_token_nor_the_client_secret_reaches_stderr_or_json_result_and_history_keeps_the_request_as_sent()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok-SECRET-1", 3600)) };
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint), HistoryDirectory = history };

        var json = await cli.RunAsync(Run("--json-result", "-i"));

        Assert.True(json.ExitCode == 0, json.ToString());
        Assert.DoesNotContain("tok-SECRET", json.Stdout + json.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t-client", json.Stdout + json.Stderr, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json.StdoutBytes);
        var header = document.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("headers").EnumerateArray()
            .Single(h => h.GetProperty("name").GetString() == "Authorization");
        Assert.True(header.GetProperty("redacted").GetBoolean());
        Assert.Contains(new HttpHeader("Authorization", "Bearer tok-SECRET-1"), (await LatestAsync(cli, history)).Request.Headers);
    }

    [Fact]
    public async Task Verbose_shows_what_was_sent_to_the_token_endpoint_and_the_request_but_never_the_token_s_answer()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok-1", 3600, "refresh-SECRET")) };
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint), HistoryDirectory = TempDirectory.CreateEmpty() };

        var first = await cli.RunAsync(Run("-v"));
        var second = await cli.RunAsync(Run("-v"));

        Assert.StartsWith($"* OAuth 2.0: asking for a token at {endpoint.Url}\n", first.Stderr, StringComparison.Ordinal);
        Assert.Contains($"> POST {endpoint.Path} HTTP/1.1\n", first.Stderr, StringComparison.Ordinal);
        Assert.Contains("> Authorization: Basic ", first.Stderr, StringComparison.Ordinal);
        Assert.Contains("< HTTP/1.1 200 OK\n", first.Stderr, StringComparison.Ordinal);
        // -v prints the request's own headers, its token among them (CLAUDE.md's one exception), but no body.
        Assert.Contains("> Authorization: Bearer tok-1\n", first.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("refresh-SECRET", first.Stderr + second.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", first.Stderr + second.Stderr, StringComparison.Ordinal);
        Assert.StartsWith($"* OAuth 2.0: using the token INU keeps for {endpoint.Url}\n", second.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("> POST", second.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_endpoint_that_refuses_stops_the_request_with_exit_2_and_what_it_answered()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (401, "{\"error\":\"invalid_client\"}") };
        var sent = 0;
        Server.Route("/oauth2-never-reached", _ =>
        {
            Interlocked.Increment(ref sent);
            return Task.CompletedTask;
        });
        var root = Collection(("r.yml", Request(Server.Url("/oauth2-never-reached"), OAuth2(endpoint.Url))));

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "r.yml");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(0, sent);
        Assert.Equal(
            $"inu: warning: {{{{secret}}}} isn't set in the request, its folders, the collection, or INU's global variables, and no environment is chosen, so it's sent as written.\n"
            + $"inu: Getting an OAuth 2.0 token from {endpoint.Url} failed: it answered 401 Unauthorized (invalid_client). Check the client id, client secret, and scope its auth sends. The request wasn't sent.\n",
            run.Stderr);
    }

    [Fact]
    public async Task A_token_in_the_query_is_sent_there_and_json_result_writes_the_url_without_it()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok/1", 3600)) };
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint, "query: access_token", query: "?a=1"), HistoryDirectory = history };

        var plain = await cli.RunAsync(Run());
        var json = await cli.RunAsync(Run("--json-result"));

        Assert.StartsWith("GET /echo?a=1&access_token=tok%2F1 HTTP/1.1\r\n", plain.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", plain.Stdout, StringComparison.Ordinal);
        Assert.Equal("", plain.Stderr);
        using var document = JsonDocument.Parse(json.StdoutBytes);
        Assert.Equal(Server.Url("/echo?a=1&access_token=<redacted>"), document.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("url").GetString());
        Assert.DoesNotContain("tok%2F1", json.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("tok/1", json.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_auto_fetch_off_and_no_token_kept_the_request_goes_without_and_says_why()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { WorkingDirectory = Shop(endpoint, settings: "\n    settings:\n      autoFetchToken: false") };

        var run = await cli.RunAsync(Run());

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.DoesNotContain("Authorization", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, endpoint.Count);
        Assert.Equal($"inu: warning: its OAuth 2.0 auth doesn't fetch a token (autoFetchToken is off) and INU keeps none for {endpoint.Url}, so it's sent without one, as Bruno sends it. Get a token on the request's Auth tab in INU's window, or turn autoFetchToken on in Bruno or the file.\n", run.Stderr);
    }

    [Fact]
    public async Task With_INU_NO_HISTORY_a_token_is_used_and_not_kept_and_nothing_is_written()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with
        {
            WorkingDirectory = Shop(endpoint),
            HistoryDirectory = history,
            Environment = new Dictionary<string, string> { ["INU_NO_HISTORY"] = "1" },
        };

        var first = await cli.RunAsync(Run());
        var second = await cli.RunAsync(Run());

        Assert.Contains("Authorization: Bearer tok-1", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("Authorization: Bearer tok-2", second.Stdout, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(history));
    }

    [Fact]
    public async Task A_bru_collection_s_client_credentials_auth_sends_its_credentials_in_the_body_by_Bruno_s_default()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var root = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(root, "bruno.json"), "{\n  \"version\": \"1\",\n  \"name\": \"Shop\",\n  \"type\": \"collection\"\n}\n", Token);
        await File.WriteAllTextAsync(
            Path.Join(root, "collection.bru"),
            $"auth {{\n  mode: oauth2\n}}\n\nauth:oauth2 {{\n  grant_type: client_credentials\n  access_token_url: {endpoint.Url}\n  client_id: shop\n  client_secret: pa ss\n  token_header_prefix: Bearer\n}}\n\nauth:oauth2:additional_params:access_token_req:body {{\n  audience: orders\n}}\n",
            Token);
        await File.WriteAllTextAsync(Path.Join(root, "r.bru"), $"meta {{\n  name: r\n  type: http\n  seq: 1\n}}\n\nget {{\n  url: {Server.Url("/echo")}\n  body: none\n  auth: inherit\n}}\n", Token);

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "r.bru");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\ngrant_type=client_credentials&client_id=shop&client_secret=pa%20ss&audience=orders", endpoint.Requests.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ctrl_C_while_waiting_for_the_token_exits_130_and_sends_nothing()
    {
        var root = Collection(("r.yml", Request(Server.Url("/echo"), OAuth2(Server.Url("/never")))));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(300));

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync(cancel.Token, "run", "r.yml", "--env-var", "secret=x");

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("", run.Stderr);
    }

    private static async Task<HistoryEntry> LatestAsync(Cli cli, string history)
    {
        var listed = await cli.RunAsync("history", "--json");
        using var json = JsonDocument.Parse(listed.Stdout);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        return (await store.GetAsync(json.RootElement[0].GetProperty("id").GetString()!, Token)).Entry!;
    }
}
