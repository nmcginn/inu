using System.Text;
using System.Text.Json;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>
/// <c>inu run</c> (M10, decision 123): a collection request sent with its variables filled in, byte
/// for byte what INU's collection tab prepares, printed, saved, and exited as <c>inu send</c> does,
/// with everything Bruno would fill in differently said on stderr.
/// </summary>
public sealed class RunCommandTests(ServerFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LoopbackServer Server => fixture.Server;

    /// <summary>
    /// A collection whose requests reach the test server only through variables: the base URL from
    /// the environment, a path from a folder, headers from the collection and the request.
    /// </summary>
    private string NewCollection()
    {
        var root = TempDirectory.CreateEmpty();
        void Write(string path, string text)
        {
            var full = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        Write("opencollection.yml", "opencollection: 1.0.0\n\ninfo:\n  name: Shop\n\nrequest:\n  headers:\n    - name: X-Client\n      value: \"{{client}}\"\n  variables:\n    - name: client\n      value: inu-tests\n    - name: api\n      value: \"{{baseUrl}}/echo\"\n");
        Write("environments/local.yml", $"name: local\nvariables:\n  - name: baseUrl\n    value: \"{Server.Url("")}\"\n  - secret: true\n    name: token\n");
        Write("environments/prod.yml", "name: prod\nvariables:\n  - name: baseUrl\n    value: https://shop.invalid\n");
        Write("users/folder.yml", "info:\n  name: Users\n  type: folder\n\nrequest:\n  variables:\n    - name: resource\n      value: users\n");
        Write("users/create.yml", """
            info:
              name: Create user
              type: http
              seq: 1

            http:
              method: POST
              url: "{{api}}/{{resource}}/:id?name={{name}}"
              headers:
                - name: Authorization
                  value: "Bearer {{token}}"
                - name: X-Dup
                  value: "1"
                - name: x-dup
                  value: "2"
              params:
                - name: id
                  value: "{{id}}"
                  type: path
              body:
                type: json
                data: |-
                  {"name": "{{name}}", "id": {{id}}}

            runtime:
              variables:
                - name: id
                  value:
                    type: number
                    data: "042"
                - name: name
                  value: 犬
            """);
        Write("users/broken.yml", "info:\n  name: Broken\n  type: http\nhttp:\n  url: [\n");
        Write("users/undefined.yml", "info:\n  name: U\n  type: http\nhttp:\n  method: GET\n  url: \"{{api}}/{{missing}}\"\n");
        Write("users/loop.yml", "info:\n  name: L\n  type: http\nhttp:\n  method: GET\n  url: \"{{api}}/{{a}}\"\nruntime:\n  variables:\n    - name: a\n      value: \"{{b}}\"\n    - name: b\n      value: \"{{a}}\"\n");
        Write("users/status.yml", "info:\n  name: S\n  type: http\nhttp:\n  method: GET\n  url: \"{{baseUrl}}/status/404\"\n");
        return root;
    }

    /// <summary>What the GUI's collection tab sends for the same file and environment: Core's preparation, sent by the engine.</summary>
    private static Task<byte[]> PreparedAsync(string root, string file, string environment, params KeyValuePair<string, string>[] overrides) =>
        PreparedAsync(root, file, environment, StoredVariables.None, overrides);

    private static async Task<byte[]> PreparedAsync(string root, string file, string environment, StoredVariables stored, params KeyValuePair<string, string>[] overrides)
    {
        var collection = (await CollectionFormats.OpenAsync(root, new PhysicalFileSystem(), Token)).Collection!;
        var (loaded, _) = await CollectionEnvironments.LoadAsync(collection, environment, new PhysicalFileSystem(), Token);
        // GetFullPath turns the '/' in "users/create.yml" into Windows' '\', as the tree's paths have it.
        var request = (CollectionRequest)collection.FindItem(Path.GetFullPath(Path.Join(root, file)))!;
        var prepared = (await CollectionRequestPreparer.PrepareAsync(collection, request, new PhysicalFileSystem(), new VariableSources { Environment = loaded, Overrides = overrides, Stored = stored }, Token)).Request!;
        var engine = new RequestEngine(FakeHostResolver.Loopback(), TimeProvider.System);
        using var result = await engine.SendAsync(prepared.ToRequestSpec(), prepared.Options, Token);
        return result.Response!.Body.ToArray();
    }

    [Fact]
    public async Task A_request_is_sent_with_its_variables_filled_in_exactly_as_INU_s_collection_tab_prepares_it()
    {
        var root = NewCollection();

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/create.yml", "--env", "local", "--env-var", "token=t0k=en");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal("", run.Stderr);
        var port = new Uri(Server.Url("")).Port;
        Assert.Equal(
            $"POST /echo/users/42?name=%E7%8A%AC HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nUser-Agent: {RequestDefaults.UserAgent}\r\nAccept: */*\r\nX-Client: inu-tests\r\nAuthorization: Bearer t0k=en\r\nX-Dup: 1\r\nx-dup: 2\r\nContent-Length: 25\r\nContent-Type: application/json\r\n\r\n{{\"name\": \"犬\", \"id\": 42}}",
            run.Stdout);
        Assert.Equal(await PreparedAsync(root, "users/create.yml", "local", new KeyValuePair<string, string>("token", "t0k=en")), run.StdoutBytes);
    }

    [Fact]
    public async Task History_keeps_the_request_as_sent_with_the_secret_and_stderr_never_shows_it_without_v()
    {
        var root = NewCollection();
        var history = TempDirectory.CreateEmpty();
        var cli = Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history };

        var run = await cli.RunAsync("run", "users/create.yml", "--env=local", "--env-var=token=s3cr3t-value");
        var verbose = await cli.RunAsync("run", "-v", "users/create.yml", "--env", "local", "--env-var", "token=s3cr3t-value");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.DoesNotContain("s3cr3t-value", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("> Authorization: Bearer s3cr3t-value", verbose.Stderr, StringComparison.Ordinal);
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var listed = await cli.RunAsync("history", "--json");
        using var json = JsonDocument.Parse(listed.Stdout);
        var entry = (await store.GetAsync(json.RootElement[0].GetProperty("id").GetString()!, Token)).Entry!;
        Assert.Contains(new HttpHeader("Authorization", "Bearer s3cr3t-value"), entry.Request.Headers);
        Assert.Equal(Server.Url("/echo/users/42?name=犬"), entry.Request.Url);
        Assert.DoesNotContain("s3cr3t-value", listed.Stdout, StringComparison.Ordinal);
    }

    /// <summary>What the window's Variables panel keeps for <paramref name="root"/>'s collection, as it keeps it (decision 127).</summary>
    private static StoredVariables Stored(string root) => new StoredVariables
    {
        Globals =
        [
            new CollectionVariable("client", "global, below the collection's", true),
            new CollectionVariable("name", "global, below the request's", true),
            new CollectionVariable("region", "eu-west-1", true),
            new CollectionVariable("apiKey", "g1obal-k3y", true, Secret: true),
        ],
    }.WithSecrets(root, "local", [new("token", "typed-in-INU")]);

    private static async Task<string> HistoryWithAsync(AppSettings settings)
    {
        var history = TempDirectory.CreateEmpty();
        Assert.Null(await new SettingsStore(new HistoryStoreOptions { Directory = history }).SaveAsync(settings, Token));
        return history;
    }

    [Fact]
    public async Task Global_variables_and_secrets_values_kept_in_INU_are_filled_in_exactly_as_the_window_fills_them_in()
    {
        var root = NewCollection();
        await File.WriteAllTextAsync(
            Path.Join(root, "users", "keyed.yml"),
            "info:\n  name: Keyed\n  type: http\nhttp:\n  method: GET\n  url: \"{{api}}/{{region}}\"\n  headers:\n    - name: X-Api-Key\n      value: \"{{apiKey}}\"\n    - name: Authorization\n      value: \"Bearer {{token}}\"\n",
            Token);
        // The window chose 'local' for the collection; inu run takes its environment from --env alone.
        var history = await HistoryWithAsync(new AppSettings { Variables = Stored(root), ChosenEnvironments = new Dictionary<string, string> { [root] = "local" } });
        var cli = Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history };

        var create = await cli.RunAsync("run", "users/create.yml", "--env", "local");
        var keyed = await cli.RunAsync("run", "users/keyed.yml", "--env", "local");
        var noEnvironment = await cli.RunAsync("run", "users/keyed.yml");

        Assert.True(create.ExitCode == 0, create.ToString());
        Assert.Equal("", create.Stderr);
        Assert.Contains("\r\nX-Client: inu-tests\r\nAuthorization: Bearer typed-in-INU\r\n", create.Stdout, StringComparison.Ordinal);
        Assert.Equal(await PreparedAsync(root, "users/create.yml", "local", Stored(root)), create.StdoutBytes);
        Assert.Equal("", keyed.Stderr);
        Assert.StartsWith("GET /echo/eu-west-1 HTTP/1.1\r\n", keyed.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nX-Api-Key: g1obal-k3y\r\nAuthorization: Bearer typed-in-INU\r\n", keyed.Stdout, StringComparison.Ordinal);
        Assert.Equal(await PreparedAsync(root, "users/keyed.yml", "local", Stored(root)), keyed.StdoutBytes);
        // Without --env, {{api}} has no base URL: the window's choice isn't inu run's.
        Assert.NotEqual(0, noEnvironment.ExitCode);
        Assert.Contains("{{baseUrl}}", noEnvironment.Stderr, StringComparison.Ordinal);

        // History keeps them as sent (decision 51), and stderr never showed them.
        var store = new HistoryStore(new HistoryStoreOptions { Directory = history });
        var listed = await store.ListAsync(new HistoryFilter(), Token);
        var latest = (await store.GetAsync(listed.Entries.First(e => e.Url.EndsWith("/eu-west-1", StringComparison.Ordinal)).Id, Token)).Entry!;
        Assert.Contains(new HttpHeader("X-Api-Key", "g1obal-k3y"), latest.Request.Headers);
        Assert.Contains(new HttpHeader("Authorization", "Bearer typed-in-INU"), latest.Request.Headers);
        Assert.DoesNotContain("typed-in-INU", create.Stderr + keyed.Stderr + noEnvironment.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("g1obal-k3y", create.Stderr + keyed.Stderr + noEnvironment.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_given_with_env_var_replaces_the_secret_s_value_kept_in_INU()
    {
        var root = NewCollection();
        var history = await HistoryWithAsync(new AppSettings { Variables = Stored(root) });

        var run = await (Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history }).RunAsync("run", "users/create.yml", "--env", "local", "--env-var", "token=for-this-run");

        Assert.Equal("", run.Stderr);
        Assert.Contains("\r\nAuthorization: Bearer for-this-run\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Variables_INU_can_t_read_are_said_once_and_the_request_still_goes_without_them()
    {
        var root = NewCollection();
        var history = await HistoryWithAsync(new AppSettings { Variables = Stored(root) });
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Join(history, HistoryLocation.DatabaseFileName)};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE settings SET value = '{oops' WHERE name = 'globalVariables'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Token));
        }

        var run = await (Cli.Piped with { WorkingDirectory = root, HistoryDirectory = history }).RunAsync("run", "users/create.yml", "--env", "local");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            $"inu: warning: INU's database, '{Path.Join(history, HistoryLocation.DatabaseFileName)}', has a setting it can't read (globalVariables), so that one is at the default. Changing a setting will replace it. The request is filled in without INU's global variables or secrets' values that couldn't be read.\n",
            run.Stderr);
        // The secrets' values could be read, and are used.
        Assert.Contains("\r\nAuthorization: Bearer typed-in-INU\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_with_no_value_is_sent_empty_with_a_warning_that_says_how_to_give_one()
    {
        var root = NewCollection();

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/create.yml", "--env", "local");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("\r\nAuthorization: Bearer \r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            "inu: warning: {{token}} is a secret of the environment 'local' with no value in INU (Bruno keeps secrets' values outside the file), so it's sent empty. Give it a value under Variables in INU's window.\n"
            + "inu: warning: or give it for this run with --env-var token=<value>.\n",
            run.Stderr);
    }

    [Fact]
    public async Task An_undefined_variable_is_sent_as_written_with_a_warning_naming_it_and_the_environments_to_choose_from()
    {
        var root = NewCollection();
        await File.WriteAllTextAsync(Path.Join(root, "users", "plain.yml"), $"info:\n  name: P\n  type: http\nhttp:\n  method: GET\n  url: \"{Server.Url("/echo/{{missing}}")}\"\n", Token);

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/plain.yml");
        var withEnvironment = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/undefined.yml", "--env", "local");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo/{{missing}} HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            "inu: warning: {{missing}} isn't set in the request, its folders, the collection, or INU's global variables, and no environment is chosen, so it's sent as written.\n"
            + "inu: warning: the collection's environments are 'local' and 'prod': choose one with --env <name>.\n",
            run.Stderr);
        Assert.Equal(0, withEnvironment.ExitCode);
        Assert.StartsWith("GET /echo/{{missing}} HTTP/1.1\r\n", withEnvironment.Stdout, StringComparison.Ordinal);
        Assert.Equal("inu: warning: {{missing}} isn't set in the request, its folders, the environment 'local', the collection, or INU's global variables, so it's sent as written.\n", withEnvironment.Stderr);
    }

    [Fact]
    public async Task Variables_in_a_loop_are_reported_and_the_request_still_goes()
    {
        var root = NewCollection();

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/loop.yml", "--env", "local");

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("GET /echo/{{a}} HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Equal("inu: warning: Variables refer to each other in a loop (a → b → a), so the reference that closes it is sent as written.\n", run.Stderr);
    }

    [Fact]
    public async Task A_bru_collection_runs_with_its_environment_as_its_YAML_twin_does()
    {
        var root = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(root, "bruno.json"), "{ \"version\": \"1\", \"name\": \"b\", \"type\": \"collection\" }", Token);
        Directory.CreateDirectory(Path.Join(root, "environments"));
        await File.WriteAllTextAsync(Path.Join(root, "environments", "local.bru"), $"vars {{\n  baseUrl: {Server.Url("")}\n}}\nvars:secret [\n  token\n]\n", Token);
        await File.WriteAllTextAsync(Path.Join(root, "get.bru"), "meta {\n  name: Get\n  type: http\n  seq: 1\n}\n\nget {\n  url: {{baseUrl}}/echo/{{id}}\n  body: none\n  auth: none\n}\n\nheaders {\n  Authorization: Bearer {{token}}\n}\n\nvars:pre-request {\n  id: 7\n}\n", Token);

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "get.bru", "--env", "local", "--env-var", "token=abc");

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal("", run.Stderr);
        Assert.StartsWith("GET /echo/7 HTTP/1.1\r\n", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("\r\nAuthorization: Bearer abc\r\n", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_output_rules_and_exit_codes_are_inu_send_s()
    {
        var root = NewCollection();
        var cli = Cli.Piped with { WorkingDirectory = root };

        var failed = await cli.RunAsync("run", "-f", "users/status.yml", "--env", "local");
        var notFailed = await cli.RunAsync("run", "users/status.yml", "--env", "local");
        var unreachable = await cli.RunAsync("run", "users/status.yml", "--env-var", "baseUrl=http://127.0.0.1:1");
        var json = await cli.RunAsync("run", "--json-result", "--no-save", "users/create.yml", "--env", "local", "--env-var", "token=t");
        var output = await cli.RunAsync("run", "-o", "body.txt", "-i", "users/create.yml", "--env", "local", "--env-var", "token=t");

        Assert.Equal(ExitCodes.HttpError, failed.ExitCode);
        Assert.Empty(failed.StdoutBytes);
        Assert.Contains("the server answered HTTP/1.1 404 Not Found", failed.Stderr, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, notFailed.ExitCode);
        Assert.Equal(ExitCodes.TransportFailure, unreachable.ExitCode);
        Assert.Equal(ExitCodes.Success, json.ExitCode);
        using (var document = JsonDocument.Parse(json.Stdout))
        {
            Assert.Equal(200, document.RootElement.GetProperty("statusCode").GetInt32());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("historyId").ValueKind);
        }

        Assert.Equal(ExitCodes.Success, output.ExitCode);
        Assert.Empty(output.StdoutBytes);
        Assert.StartsWith("HTTP/1.1 200", output.Stderr, StringComparison.Ordinal);
        Assert.StartsWith("POST /echo/users/42", await File.ReadAllTextAsync(Path.Join(root, "body.txt"), Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ctrl_C_mid_response_exits_130_and_prints_nothing()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Server.Route("/run/hang", async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });
        var root = NewCollection();
        await File.WriteAllTextAsync(Path.Join(root, "hang.yml"), "info:\n  name: H\n  type: http\nhttp:\n  method: GET\n  url: \"{{baseUrl}}/run/hang\"\n", Token);
        using var ctrlC = new CancellationTokenSource();

        var running = (Cli.Piped with { WorkingDirectory = root }).RunAsync(ctrlC.Token, "run", "hang.yml", "--env", "local");
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await ctrlC.CancelAsync();
        var run = await running.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(ExitCodes.Cancelled, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
    }

    public static TheoryData<string[], string> Refusals => new()
    {
        { ["run"], "inu: inu run needs a request file from a Bruno collection, for example: inu run api/users/get-user.yml --env local\n" },
        { ["run", "users/create.yml", "users/loop.yml"], "inu: inu run sends one request file, but got two: 'users/create.yml' and 'users/loop.yml'. Quote a path that contains spaces, or run them one at a time.\n" },
        { ["run", "users/create.yml", "-H", "X-Extra: 1"], "inu: -H/--header doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.\n" },
        { ["run", "users/create.yml", "-d", "a=b"], "inu: -d doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.\n" },
        { ["run", "users/create.yml", "-L"], "inu: -L/--location (the request's followRedirects setting decides) doesn't apply to inu run, which sends the request as its file has it. Change the request in its file (in INU or Bruno), or send it as you want it with inu send.\n" },
        { ["run", "users/create.yml", "--env"], "inu: --env needs the name of one of the collection's environments, such as --env local.\n" },
        { ["run", "users/create.yml", "--env", "local", "--env", "prod"], "inu: --env is given twice ('local' and 'prod'). A request is sent with one environment.\n" },
        { ["run", "users/create.yml", "--env-var", "token"], "inu: --env-var takes name=value, such as --env-var token=abc123: the name, '=', then the value, as one argument.\n" },
        { ["run", "users/create.yml", "--env-var", "=value"], "inu: --env-var takes name=value, such as --env-var token=abc123: the name, '=', then the value, as one argument.\n" },
        { ["run", "users/create.yml", "--env", "staging"], "inu: The collection 'Shop' has no environment 'staging'. It has 'local' and 'prod'.\n" },
        { ["run", "users/folder.yml"], "inu: users/folder.yml holds the settings of a folder, not a request. Give a request's file.\n" },
        { ["run", "environments/local.yml"], "inu: environments/local.yml is an environment, not a request. Give a request's file, and the environment with --env local.\n" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task What_inu_run_can_t_do_is_refused_with_what_to_do_instead(string[] args, string stderr)
    {
        var root = NewCollection();

        var run = await (Cli.Piped with { WorkingDirectory = root }).RunAsync(args);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal(NormaliseSeparators(stderr), NormaliseSeparators(run.Stderr));
    }

    /// <summary>The messages name paths with the platform's separator; the expected ones are written with '/'.</summary>
    private static string NormaliseSeparators(string text) => text.Replace('/', Path.DirectorySeparatorChar);

    [Fact]
    public async Task A_file_outside_a_collection_or_one_Bruno_can_t_read_says_where_and_why()
    {
        var root = NewCollection();
        var outside = TempDirectory.CreateEmpty();
        await File.WriteAllTextAsync(Path.Join(outside, "loose.yml"), "info:\n  name: x\n  type: http\n", Token);

        var broken = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/broken.yml");
        var loose = await (Cli.Piped with { WorkingDirectory = outside }).RunAsync("run", "loose.yml");
        var missing = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users/nope.yml");
        var folder = await (Cli.Piped with { WorkingDirectory = root }).RunAsync("run", "users");

        Assert.Equal(ExitCodes.UsageError, broken.ExitCode);
        Assert.StartsWith($"inu: Bruno can't read {Path.Join(root, "users", "broken.yml")}, so there's no request to send: broken.yml, line 5", broken.Stderr, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.UsageError, loose.ExitCode);
        Assert.Equal($"inu: {Path.Join(outside, "loose.yml")} isn't in a Bruno collection: neither its folder nor one above it has an opencollection.yml or a bruno.json.\n", loose.Stderr);
        Assert.Equal(ExitCodes.UsageError, missing.ExitCode);
        Assert.Equal($"inu: There's no file {Path.Join(root, "users", "nope.yml")}. Check the path; a request file ends in .yml or .bru.\n", missing.Stderr);
        Assert.Equal(ExitCodes.UsageError, folder.ExitCode);
        Assert.Equal($"inu: {Path.Join(root, "users")} is a folder. inu run sends one request: give its file, such as {Path.Join(root, "users", "get-user.yml")}.\n", folder.Stderr);
    }

    [Fact]
    public async Task Help_lists_its_options_and_the_top_level_help_names_it()
    {
        var help = await CliRun.OfAsync("run", "--help");
        var top = await CliRun.OfAsync("--help");

        Assert.Equal(0, help.ExitCode);
        Assert.StartsWith("Usage: inu run <file> [--env <name>]", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("--env-var <name=value>", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("inu run <file> [--env <name>]", top.Stdout, StringComparison.Ordinal);
        Assert.Contains("Did you mean 'run'?", Encoding.UTF8.GetString((await CliRun.OfAsync("rnu")).StderrBytes), StringComparison.Ordinal);
    }
}
