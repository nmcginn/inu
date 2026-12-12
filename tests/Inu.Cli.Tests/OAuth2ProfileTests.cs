using System.Text.Json;
using Inu.Core;
using Inu.Core.Auth;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Testing;
using Microsoft.Data.Sqlite;

namespace Inu.Cli.Tests;

/// <summary>
/// M11c (decision 132): <c>inu send --oauth2-profile &lt;name&gt;</c> gets a client-credentials
/// token with a profile kept in INU's database, from a fake token endpoint on loopback, keeps it in
/// the token cache M11b built for the next send (and for a collection with the same client), and
/// sends <c>Authorization: Bearer</c> with it. An unknown profile names the ones there are; the
/// token and the client secret never reach stderr (without <c>-v</c>) or <c>--json-result</c>.
/// </summary>
public sealed class OAuth2ProfileTests(ServerFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoopbackServer Server => fixture.Server;

    private string Authority => $"127.0.0.1:{Server.HttpPort}";

    private static string Ua => $"inu/{ProductInfo.Version}";

    private static OAuth2Profile Profile(string tokenUrl, string name = "staging", bool basic = false) => new()
    {
        Name = name,
        TokenUrl = tokenUrl,
        ClientId = "shop",
        ClientSecret = "s3cr3t client",
        Scope = "orders:read",
        CredentialsInHeader = basic,
    };

    /// <summary>A history directory whose database has <paramref name="profiles"/>, as the window's Save leaves it.</summary>
    private static async Task<string> HistoryWithAsync(params OAuth2Profile[] profiles)
    {
        var directory = TempDirectory.CreateEmpty();
        var error = await new SettingsStore(new HistoryStoreOptions { Directory = directory }).SaveAsync(new AppSettings { OAuth2Profiles = profiles }, Token);
        Assert.Null(error);
        return directory;
    }

    [Fact]
    public async Task Inu_send_asks_for_a_token_with_the_profile_and_sends_it_as_a_Bearer_token_after_Host()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url)) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", "-H", "X-Trace: 1", Server.Url("/echo"));

        Assert.True(run.ExitCode == 0, run.ToString());
        // Where curl puts -u's and --oauth2-bearer's Authorization, so it reads the same as --bearer would.
        Assert.Equal($"GET /echo HTTP/1.1\r\nHost: {Authority}\r\nAuthorization: Bearer tok-1\r\nUser-Agent: {Ua}\r\nAccept: */*\r\nX-Trace: 1\r\n\r\n", run.Stdout);
        Assert.Equal("", run.Stderr);
        // The token request M11b sends for a collection's client credentials: the credentials in the body, Bruno's default.
        const string body = "grant_type=client_credentials&scope=orders%3Aread&client_id=shop&client_secret=s3cr3t%20client";
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}",
            endpoint.Requests.Single());
    }

    [Fact]
    public async Task A_profile_that_sends_its_client_as_Basic_auth_does_and_leaves_it_out_of_the_body()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url, basic: true)) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", "-d", "a=1", Server.Url("/echo"));

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.StartsWith($"POST /echo HTTP/1.1\r\nHost: {Authority}\r\nAuthorization: Bearer tok-1\r\n", run.Stdout, StringComparison.Ordinal);
        var basic = Convert.ToBase64String("shop:s3cr3t client"u8.ToArray());
        const string body = "grant_type=client_credentials&scope=orders%3Aread";
        Assert.Equal(
            $"POST {endpoint.Path} HTTP/1.1\r\nHost: {Authority}\r\nUser-Agent: {Ua}\r\nContent-Type: application/x-www-form-urlencoded\r\nAccept: application/json\r\nAuthorization: Basic {basic}\r\nContent-Length: {body.Length}\r\n\r\n{body}",
            endpoint.Requests.Single());
    }

    [Fact]
    public async Task The_token_is_kept_and_reused_by_the_next_send_until_it_expires_and_the_cache_holds_it_once()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var history = await HistoryWithAsync(Profile(endpoint.Url));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        var cli = Cli.Piped with { HistoryDirectory = history, Time = clock };

        var first = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));
        var second = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        var third = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));

        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", second.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer tok-2\r\n", third.Stdout, StringComparison.Ordinal);
        Assert.Equal(2, endpoint.Count);

        await using var connection = new SqliteConnection($"Data Source={Path.Join(history, "history.db")};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Token);
        await using var select = connection.CreateCommand();
        select.CommandText = "SELECT token_url, client_id, scope, access_token FROM oauth2_tokens";
        await using var reader = await select.ExecuteReaderAsync(Token);
        Assert.True(await reader.ReadAsync(Token));
        Assert.Equal((endpoint.Url, "shop", "orders:read", "tok-2"), (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        Assert.False(await reader.ReadAsync(Token));
    }

    [Fact]
    public async Task A_collection_with_the_same_client_and_the_profile_share_one_token()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var history = await HistoryWithAsync(Profile(endpoint.Url));
        var root = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(root, "opencollection.yml"), "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n", Token);
        await File.WriteAllTextAsync(
            Path.Join(root, "r.yml"),
            $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{Server.Url("/echo")}\"\n  auth:\n    type: oauth2\n    flow: client_credentials\n    accessTokenUrl: \"{endpoint.Url}\"\n    credentials:\n      clientId: shop\n      clientSecret: other-spelling-same-client\n    scope: orders:read\n    tokenConfig:\n      placement:\n        header: Bearer\n",
            Token);
        var cli = Cli.Piped with { HistoryDirectory = history, WorkingDirectory = root };

        var send = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));
        var run = await cli.RunAsync("run", "r.yml");

        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", send.Stdout, StringComparison.Ordinal);
        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, endpoint.Count);
    }

    [Fact]
    public async Task An_unknown_profile_names_the_ones_there_are_exits_1_and_sends_nothing()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var sent = 0;
        Server.Route("/oauth2-profile-never-reached", _ =>
        {
            Interlocked.Increment(ref sent);
            return Task.CompletedTask;
        });
        var cli = Cli.Piped with
        {
            HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url), Profile(endpoint.Url, "prod"), Profile(endpoint.Url, "dev box")),
        };

        var run = await cli.RunAsync("send", "--oauth2-profile", "stagign", Server.Url("/oauth2-profile-never-reached"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(
            "inu: there's no OAuth 2.0 profile called 'stagign'. INU has 'staging', 'prod' and 'dev box', under Settings → OAuth 2.0 profiles in INU's window.\n",
            run.Stderr);
        Assert.Equal(0, endpoint.Count);
        Assert.Equal(0, sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_no_profiles_or_no_history_at_all_it_says_where_profiles_are_made(bool noHistoryDirectory)
    {
        var cli = Cli.Piped with { NoHistoryDirectory = noHistoryDirectory };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", "http://127.0.0.1:9/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal(
            "inu: there's no OAuth 2.0 profile called 'staging': INU has none yet. Add one under Settings → OAuth 2.0 profiles in INU's window, then give its name to --oauth2-profile.\n",
            run.Stderr);
    }

    [Fact]
    public async Task A_name_spelled_in_another_case_finds_the_one_profile_it_matches()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url, "Staging")) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Contains("\r\nAuthorization: Bearer tok-1\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Profiles_that_cant_be_read_stop_the_request_and_say_why()
    {
        var history = await HistoryWithAsync(Profile("http://127.0.0.1:9/token"));
        await using (var connection = new SqliteConnection($"Data Source={Path.Join(history, "history.db")};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var update = connection.CreateCommand();
            update.CommandText = "UPDATE settings SET value = '[{\"name\": \"staging\"}]' WHERE name = 'oauth2Profiles'";
            Assert.Equal(1, await update.ExecuteNonQueryAsync(Token));
        }

        var run = await (Cli.Piped with { HistoryDirectory = history }).RunAsync("send", "--oauth2-profile", "staging", "http://127.0.0.1:9/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal(
            $"inu: INU's database, '{Path.Join(history, "history.db")}', has a setting it can't read (oauth2Profiles), so that one is at the default. Changing a setting will replace it. So the OAuth 2.0 profile 'staging' can't be used, and the request wasn't sent.\n",
            run.Stderr);
    }

    [Fact]
    public async Task Neither_the_token_nor_the_client_secret_reaches_stderr_or_json_result_and_history_keeps_the_request_as_sent()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok-SECRET-1", 3600)) };
        var history = await HistoryWithAsync(Profile(endpoint.Url));
        var cli = Cli.Piped with { HistoryDirectory = history };

        var json = await cli.RunAsync("send", "--oauth2-profile", "staging", "--json-result", "-i", Server.Url("/echo"));

        Assert.True(json.ExitCode == 0, json.ToString());
        Assert.DoesNotContain("tok-SECRET", json.Stdout + json.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", json.Stdout + json.Stderr, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json.StdoutBytes);
        var header = document.RootElement.GetProperty("exchanges")[0].GetProperty("request").GetProperty("headers").EnumerateArray()
            .Single(h => h.GetProperty("name").GetString() == "Authorization");
        Assert.True(header.GetProperty("redacted").GetBoolean());

        // Kept as sent, by the maintainer's decision (51), so the entry can be re-sent.
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var id = document.RootElement.GetProperty("historyId").GetString()!;
        var entry = (await store.GetAsync(id, Token)).Entry!;
        Assert.Contains(new HttpHeader("Authorization", "Bearer tok-SECRET-1"), entry.Request.Headers);
    }

    [Fact]
    public async Task Verbose_shows_the_token_request_then_the_kept_token_but_never_the_endpoint_s_answer()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (200, FakeTokenEndpoint.Token("tok-1", 3600)) };
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url)) };

        var first = await cli.RunAsync("send", "--oauth2-profile", "staging", "-v", Server.Url("/echo"));
        var second = await cli.RunAsync("send", "--oauth2-profile", "staging", "-v", Server.Url("/echo"));

        Assert.StartsWith($"* OAuth 2.0: asking for a token at {endpoint.Url}\n", first.Stderr, StringComparison.Ordinal);
        Assert.Contains($"> POST {endpoint.Path} HTTP/1.1\n", first.Stderr, StringComparison.Ordinal);
        Assert.Contains("< HTTP/1.1 200 OK\n", first.Stderr, StringComparison.Ordinal);
        Assert.Contains("> Authorization: Bearer tok-1\n", first.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", first.Stderr + second.Stderr, StringComparison.Ordinal);
        // The secret goes in the token request's body, which -v never prints.
        Assert.DoesNotContain("s3cr3t", first.Stderr + second.Stderr, StringComparison.Ordinal);
        Assert.StartsWith($"* OAuth 2.0: using the token INU keeps for {endpoint.Url}\n", second.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("> POST", second.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_endpoint_that_refuses_stops_the_request_with_exit_2_and_says_where_the_profile_is()
    {
        var endpoint = new FakeTokenEndpoint(Server) { Answer = _ => (401, "{\"error\":\"invalid_client\",\"error_description\":\"Bad secret\"}") };
        var sent = 0;
        Server.Route("/oauth2-profile-refused", _ =>
        {
            Interlocked.Increment(ref sent);
            return Task.CompletedTask;
        });
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url)) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/oauth2-profile-refused"));

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(0, sent);
        Assert.Equal(
            $"inu: Getting an OAuth 2.0 token from {endpoint.Url} failed: it answered 401 Unauthorized (invalid_client: Bad secret). Check the client id, client secret, and scope its auth sends. The request wasn't sent. The profile 'staging' is under Settings → OAuth 2.0 profiles in INU's window.\n",
            run.Stderr);
    }

    [Fact]
    public async Task A_token_url_that_cant_be_sent_to_says_so_without_pointing_at_a_collection()
    {
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile("not a url")) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", "http://127.0.0.1:9/");

        Assert.Equal(ExitCodes.TransportFailure, run.ExitCode);
        Assert.Equal(
            "inu: Getting an OAuth 2.0 token failed: its token URL 'not a url' isn't one INU can send to. Check its access token URL. The request wasn't sent. The profile 'staging' is under Settings → OAuth 2.0 profiles in INU's window.\n",
            run.Stderr);
    }

    [Fact]
    public async Task The_token_request_goes_through_the_same_proxy_as_the_request()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        await using var proxy = LoopbackProxy.Start();
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url)) };

        var run = await cli.RunAsync("send", "--oauth2-profile", "staging", "-x", proxy.Address, Server.Url("/echo"));

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal([$"POST {endpoint.Url} HTTP/1.1", $"GET {Server.Url("/echo")} HTTP/1.1"], proxy.Heads.Select(h => h[..h.IndexOf("\r\n", StringComparison.Ordinal)]));
    }

    [Fact]
    public async Task With_INU_NO_HISTORY_the_profile_is_read_and_its_token_used_but_not_kept()
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var history = await HistoryWithAsync(Profile(endpoint.Url));
        var cli = Cli.Piped with { HistoryDirectory = history, Environment = new Dictionary<string, string> { ["INU_NO_HISTORY"] = "1" } };

        var first = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));
        var second = await cli.RunAsync("send", "--oauth2-profile", "staging", Server.Url("/echo"));

        Assert.Contains("Authorization: Bearer tok-1", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("Authorization: Bearer tok-2", second.Stdout, StringComparison.Ordinal);
        Assert.Empty((await new HistoryStore(new HistoryStoreOptions { Directory = history }).ListAsync(new HistoryFilter(), Token)).Entries);
    }

    [Fact]
    public async Task Ctrl_C_while_waiting_for_the_token_exits_130_and_sends_nothing()
    {
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(Server.Url("/never"))) };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(300));

        var run = await cli.RunAsync(cancel.Token, "send", "--oauth2-profile", "staging", Server.Url("/echo"));

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("", run.Stderr);
    }

    public static TheoryData<string[], string> Refused() => new()
    {
        { ["send", "--oauth2-profile", "staging", "-u", "admin:hunter2", "http://127.0.0.1:9/"], "inu: -u and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> gets a token with a profile kept in INU, -u user:password sends Basic auth.\n" },
        { ["send", "--bearer", "t0ken", "--oauth2-profile", "staging", "http://127.0.0.1:9/"], "inu: --bearer and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> gets a token with a profile kept in INU, --bearer <token> sends a token you have.\n" },
        { ["send", "--oauth2-profile", "staging", "-H", "authorization: Token mine", "http://127.0.0.1:9/"], "inu: -H 'Authorization…' and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> sends 'Authorization: Bearer <token>' with the profile's token, or -H sets the header as you type it.\n" },
        { ["send", "--oauth2-profile", "staging", "-H", "Authorization:", "http://127.0.0.1:9/"], "inu: -H 'Authorization…' and --oauth2-profile both set the Authorization header. Give one: --oauth2-profile <name> sends 'Authorization: Bearer <token>' with the profile's token, or -H sets the header as you type it.\n" },
        { ["send", "--oauth2-profile", "staging", "--oauth2-profile", "prod", "http://127.0.0.1:9/"], "inu: --oauth2-profile was given twice ('staging' and 'prod'). A request is sent with one token; keep one.\n" },
        { ["send", "--oauth2-profile", "", "http://127.0.0.1:9/"], "inu: --oauth2-profile needs the name of a profile under Settings → OAuth 2.0 profiles in INU's window, such as --oauth2-profile staging; it was given an empty one.\n" },
        { ["send", "http://127.0.0.1:9/", "--oauth2-profile"], "inu: --oauth2-profile needs the name of a profile under Settings → OAuth 2.0 profiles in INU's window, such as --oauth2-profile staging.\n" },
        { ["send", "--oauth2-profile=staging", "http://127.0.0.1:9/"], "inu: --oauth2-profile=<value> isn't understood: like curl, inu takes an option's value as the next argument. Write --oauth2-profile <name>.\n" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Another_auth_beside_a_profile_or_a_profile_given_badly_is_a_usage_error_that_asks_for_no_token(string[] args, string stderr)
    {
        var endpoint = new FakeTokenEndpoint(Server);
        var cli = Cli.Piped with { HistoryDirectory = await HistoryWithAsync(Profile(endpoint.Url), Profile(endpoint.Url, "prod")) };

        var run = await cli.RunAsync(args);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal(stderr, run.Stderr);
        Assert.DoesNotContain("hunter2", run.Stderr, StringComparison.Ordinal);
        Assert.Equal(0, endpoint.Count);
    }

    [Fact]
    public async Task Inu_run_refuses_a_profile_because_the_request_s_auth_is_its_file_s()
    {
        var run = await CliRun.OfAsync("run", "r.yml", "--oauth2-profile", "staging");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal(
            "inu: --oauth2-profile (the request's auth is its file's) doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.\n",
            run.Stderr);
    }

    [Fact]
    public async Task Help_names_the_option()
    {
        var run = await CliRun.OfAsync("send", "--help");

        Assert.Contains("--oauth2-profile <name>  OAuth 2.0 client credentials", run.Stdout, StringComparison.Ordinal);
    }
}
