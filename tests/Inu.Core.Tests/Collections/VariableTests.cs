using System.Text;
using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M10 (decision 123): a collection request's <c>{{variables}}</c> are filled in as Bruno's CLI fills
/// them, from the request, its folders, the collection, an environment, and <c>.env</c>; and what
/// can't be filled in is sent as written and said, never looped or dropped.
/// </summary>
public sealed class VariableTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private const string Root = "opencollection: 1.0.0\ninfo:\n  name: c\n";

    /// <summary>A collection written to a fresh directory: relative path and text for each file.</summary>
    internal static async Task<CollectionTree> CollectionAsync(params (string Path, string Text)[] files)
    {
        var directory = NewDirectory();
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, Token);
        }

        var result = await CollectionFormats.OpenAsync(directory, Disk, Token);
        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(result.Collection!.BrokenFiles);
        return result.Collection!;
    }

    private static CollectionRequest Find(CollectionTree collection, string relative) =>
        // GetFullPath turns a '/' in the relative path into Windows' '\', as the tree's paths have it.
        (CollectionRequest)collection.FindItem(Path.GetFullPath(Path.Combine(collection.Directory, relative)))!;

    private static async Task<PreparedRequest> PrepareAsync(CollectionTree collection, string relative, string? environment = null, VariableSources? sources = null)
    {
        sources ??= VariableSources.None;
        if (environment is not null)
        {
            var (loaded, error) = await CollectionEnvironments.LoadAsync(collection, environment, Disk, Token);
            Assert.Null(error);
            sources = sources with { Environment = loaded };
        }

        var result = await CollectionRequestPreparer.PrepareAsync(collection, Find(collection, relative), Disk, sources, Token);
        Assert.Null(result.Error);
        return result.Request!;
    }

    /// <summary>A request file: GET <paramref name="url"/>, with YAML lines added under <c>http:</c> and at the end.</summary>
    private static string Request(string url, string http = "", string rest = "") =>
        $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{url}\"\n{http}\n{rest}";

    private static string Vars(string indent, params (string Name, string Value)[] variables) =>
        $"{indent}variables:\n" + string.Concat(variables.Select(v => $"{indent}  - name: {v.Name}\n{indent}    value: \"{v.Value}\"\n"));

    private static string Env(params (string Name, string Value)[] variables) =>
        "name: e\n" + Vars("", variables);

    private static string Header(PreparedRequest request, string name) => request.Headers.Single(h => h.Name == name).Value;

    [Theory]
    // Bruno's CLI: request over folder over environment over collection (interpolate-vars.js).
    [InlineData(true, true, true, true, "request")]
    [InlineData(true, true, true, false, "folder")]
    [InlineData(true, true, false, false, "environment")]
    [InlineData(true, false, false, false, "collection")]
    [InlineData(false, false, true, false, "folder")]
    [InlineData(false, true, false, true, "request")]
    public async Task A_name_set_at_several_scopes_takes_the_value_of_the_nearest_one_as_Bruno_s_CLI_orders_them(
        bool inCollection, bool inEnvironment, bool inFolder, bool inRequest, string expected)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + (inCollection ? "request:\n" + Vars("  ", ("who", "collection")) : "")),
            ("environments/local.yml", inEnvironment ? Env(("who", "environment")) : Env()),
            ("api/folder.yml", "info:\n  name: api\n  type: folder\n" + (inFolder ? "request:\n" + Vars("  ", ("who", "folder")) : "")),
            ("api/r.yml", Request("http://h.test/{{who}}", rest: inRequest ? "runtime:\n" + Vars("  ", ("who", "request")) : "")));

        var prepared = await PrepareAsync(collection, "api/r.yml", "local");

        Assert.Equal($"http://h.test/{expected}", prepared.Url);
        Assert.Empty(prepared.Notes);
    }

    [Fact]
    public async Task A_deeper_folder_s_variable_replaces_one_above_it()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("a/folder.yml", "info:\n  name: a\n  type: folder\nrequest:\n" + Vars("  ", ("x", "outer"), ("y", "outer"))),
            ("a/b/folder.yml", "info:\n  name: b\n  type: folder\nrequest:\n" + Vars("  ", ("x", "inner"))),
            ("a/b/r.yml", Request("http://h.test/{{x}}/{{y}}")));

        Assert.Equal("http://h.test/inner/outer", (await PrepareAsync(collection, "a/b/r.yml")).Url);
    }

    [Fact]
    public async Task Variables_are_filled_in_wherever_Bruno_fills_them_in()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n  headers:\n    - name: X-From-Collection\n      value: \"{{token}}\"\n" + Vars("  ", ("token", "t0k"), ("id", "42"), ("name", "Ada Lovelace"), ("h", "X-Named"))),
            ("json.yml", Request(
                "http://h.test/users/:id?q={{name}}",
                "  headers:\n    - name: \"{{h}}\"\n      value: \"v-{{id}}\"\n    - name: X-Off\n      value: \"{{nowhere}}\"\n      disabled: true\n  params:\n    - name: id\n      value: \"{{id}}\"\n      type: path\n  body:\n    type: json\n    data: '{\"name\": \"{{name}}\"}'\n")),
            ("form.yml", Request(
                "http://h.test/f",
                "  body:\n    type: form-urlencoded\n    data:\n      - name: \"{{name}}\"\n        value: \"{{name}}\"\n")),
            ("text.yml", Request("http://h.test/t", "  body:\n    type: text\n    data: \"id={{id}}\"\n")),
            ("gql.yml", "info:\n  name: g\n  type: graphql\n\ngraphql:\n  method: POST\n  url: http://h.test/graphql\n  body:\n    query: \"query { user(id: {{id}}) { name } }\"\n    variables: '{\"n\": \"{{name}}\"}'\n"));

        var json = await PrepareAsync(collection, "json.yml");
        Assert.Equal("http://h.test/users/42?q=Ada Lovelace", json.Url);
        Assert.Equal("t0k", Header(json, "X-From-Collection"));
        Assert.Equal("v-42", Header(json, "X-Named"));
        Assert.Equal("{{nowhere}}", Header(json, "X-Off"));
        Assert.Equal("{\"name\": \"Ada Lovelace\"}", Encoding.UTF8.GetString(json.Body.Span));
        Assert.Equal(json.Body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), Header(json, "Content-Length"));

        // A disabled row isn't sent, so what it refers to isn't asked for.
        Assert.Empty(json.Notes);
        Assert.Empty(json.UndefinedVariables);

        // A form field's value is filled in, its name isn't, as in Bruno.
        Assert.Equal("%7B%7Bname%7D%7D=Ada+Lovelace", Encoding.UTF8.GetString((await PrepareAsync(collection, "form.yml")).Body.Span));
        Assert.Equal("id=42", Encoding.UTF8.GetString((await PrepareAsync(collection, "text.yml")).Body.Span));
        Assert.Equal(
            "{\"query\":\"query { user(id: 42) { name } }\",\"variables\":{\"n\":\"Ada Lovelace\"}}",
            Encoding.UTF8.GetString((await PrepareAsync(collection, "gql.yml")).Body.Span));
    }

    [Fact]
    public async Task Unicode_in_a_value_reaches_the_path_and_query_as_written()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n" + Vars("  ", ("city", "東京"), ("q", "café ☕"))),
            ("r.yml", Request("http://[::1]:8080/cities/{{city}}?q={{q}}")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal("http://[::1]:8080/cities/東京?q=café ☕", prepared.Url);
        Assert.Equal("[::1]:8080", Header(prepared, "Host"));
    }

    [Fact]
    public async Task A_value_with_references_in_it_has_them_filled_in_too()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n" + Vars("  ", ("scheme", "https"), ("host", "{{sub}}.example.test"), ("base", "{{scheme}}://{{host}}/{{version}}"))),
            ("environments/prod.yml", Env(("sub", "api"))),
            ("r.yml", Request("{{base}}/users", rest: "runtime:\n" + Vars("  ", ("version", "v2")))));

        var prepared = await PrepareAsync(collection, "r.yml", "prod");

        Assert.Equal("https://api.example.test/v2/users", prepared.Url);
        Assert.Empty(prepared.Notes);
    }

    [Fact]
    public async Task Variables_that_refer_to_each_other_in_a_loop_are_reported_and_never_followed()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n" + Vars("  ", ("a", "x{{b}}"), ("b", "y{{a}}"), ("self", "<{{self}}>"))),
            ("r.yml", Request("http://h.test/{{a}}/{{self}}")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal("http://h.test/xy{{a}}/<{{self}}>", prepared.Url);
        Assert.Equal(
            [
                "Variables refer to each other in a loop (a → b → a), so the reference that closes it is sent as written.",
                "Variables refer to each other in a loop (self → self), so the reference that closes it is sent as written.",
            ],
            prepared.Notes);
        Assert.Empty(prepared.UndefinedVariables);
    }

    [Fact]
    public async Task An_undefined_variable_is_sent_exactly_as_written_and_named_once_in_a_note()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n" + Vars("  ", ("off", "on")) + "    - name: disabled\n      value: x\n      disabled: true\n"),
            ("environments/local.yml", Env()),
            ("r.yml", Request("http://h.test/{{missing}}/{{ off }}/{{disabled}}?again={{missing}}", "  headers:\n    - name: X-Nested\n      value: \"{{wrapper}}\"\n", "runtime:\n" + Vars("  ", ("wrapper", "[{{inner}}]")))));

        var withoutEnvironment = await PrepareAsync(collection, "r.yml");
        var withEnvironment = await PrepareAsync(collection, "r.yml", "local");

        // Bruno takes what's between the braces exactly: "{{ off }}" is the name " off ", which nothing sets.
        Assert.Equal("http://h.test/{{missing}}/{{ off }}/{{disabled}}?again={{missing}}", withoutEnvironment.Url);
        Assert.Equal("[{{inner}}]", Header(withoutEnvironment, "X-Nested"));
        Assert.Equal(["missing", " off ", "disabled", "inner"], withoutEnvironment.UndefinedVariables);
        Assert.Equal(
            ["{{missing}}, {{ off }}, {{disabled}}, and {{inner}} aren't set in the request, its folders, the collection, or INU's global variables, and no environment is chosen, so they're sent as written."],
            withoutEnvironment.Notes);
        Assert.Equal(
            ["{{missing}}, {{ off }}, {{disabled}}, and {{inner}} aren't set in the request, its folders, the environment 'local', the collection, or INU's global variables, so they're sent as written."],
            withEnvironment.Notes);
    }

    [Fact]
    public async Task Bruno_s_generated_values_are_sent_as_written_and_said_so()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("r.yml", Request("http://h.test/{{$randomUUID}}?t={{$timestamp}}")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal("http://h.test/{{$randomUUID}}?t={{$timestamp}}", prepared.Url);
        Assert.Equal(["{{$randomUUID}} and {{$timestamp}} are Bruno's generated values, which INU doesn't make, so they're sent as written."], prepared.Notes);
        Assert.Empty(prepared.UndefinedVariables);
    }

    [Fact]
    public async Task An_environment_s_secret_is_sent_empty_as_Bruno_s_CLI_sends_it_unless_a_value_is_given_for_the_run()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/prod.yml", "name: prod\nvariables:\n  - name: user\n    value: ada\n  - secret: true\n    name: token\n"),
            ("r.yml", Request("http://h.test/x", "  headers:\n    - name: Authorization\n      value: \"Bearer {{token}}\"\n")));

        var empty = await PrepareAsync(collection, "r.yml", "prod");
        var given = await PrepareAsync(collection, "r.yml", "prod", new VariableSources { Overrides = [new("token", "s3cr3t"), new("extra", "1")] });

        Assert.Equal("Bearer ", Header(empty, "Authorization"));
        Assert.Equal(["token"], empty.EmptySecrets);
        Assert.Equal(["{{token}} is a secret of the environment 'prod' with no value in INU (Bruno keeps secrets' values outside the file), so it's sent empty. Give it a value under Variables in INU's window."], empty.Notes);
        Assert.Equal("Bearer s3cr3t", Header(given, "Authorization"));
        Assert.Empty(given.EmptySecrets);
        Assert.Empty(given.Notes);
    }

    [Fact]
    public async Task A_value_given_for_the_run_replaces_the_environment_s_and_not_a_folder_s_or_the_request_s()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/local.yml", Env(("a", "env"), ("b", "env"))),
            ("r.yml", Request("http://h.test/{{a}}/{{b}}", rest: "runtime:\n" + Vars("  ", ("b", "request")))));

        var prepared = await PrepareAsync(collection, "r.yml", "local", new VariableSources { Overrides = [new("a", "given"), new("b", "given")] });

        Assert.Equal("http://h.test/given/request", prepared.Url);
    }

    [Fact]
    public async Task Typed_values_are_filled_in_as_Bruno_turns_them_into_text()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + """
                request:
                  variables:
                    - name: price
                      value:
                        type: number
                        data: " 1.50 "
                    - name: notNumber
                      value:
                        type: number
                        data: abc
                    - name: big
                      value:
                        type: number
                        data: "1e21"
                    - name: flag
                      value:
                        type: boolean
                        data: "true"
                    - name: user
                      value:
                        type: object
                        data: '{ "id": 7, "tags": ["a", "b"], "address": { "city": "Oslo" }, "ratio": 1.0 }'
                    - name: notObject
                      value:
                        type: object
                        data: '"just text"'
                """),
            ("r.yml", Request("http://h.test/{{price}}/{{notNumber}}/{{big}}/{{flag}}/{{user.id}}/{{user.address.city}}/{{user.tags.1}}/{{notObject}}/{{user.nope}}", "  body:\n    type: json\n    data: '{{user}}'\n")));

        var prepared = await PrepareAsync(collection, "r.yml");

        Assert.Equal("http://h.test/1.5/abc/1e+21/true/7/Oslo/b/\"just text\"/{{user.nope}}", prepared.Url);
        Assert.Equal("{\"id\":7,\"tags\":[\"a\",\"b\"],\"address\":{\"city\":\"Oslo\"},\"ratio\":1}", Encoding.UTF8.GetString(prepared.Body.Span));
        Assert.Equal(["user.nope"], prepared.UndefinedVariables);
    }

    [Fact]
    public async Task Process_env_comes_from_the_collection_s_dot_env_file_over_the_environment_INU_runs_in()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            (".env", "# secrets\nexport TOKEN=from-file # a comment\nQUOTED=\"line one\\nline two\"\nSINGLE='a # b'\n"),
            ("environments/ci.yml", Env(("auth", "Bearer {{process.env.TOKEN}}"))),
            ("r.yml", Request("http://h.test/{{process.env.HOME_DIR}}/{{process.env.TOKEN}}/{{process.env.SINGLE}}/{{process.env.NOWHERE}}", "  headers:\n    - name: Authorization\n      value: \"{{auth}}\"\n    - name: X-Quoted\n      value: \"{{process.env.QUOTED}}\"\n")));
        var process = new Dictionary<string, string> { ["HOME_DIR"] = "home", ["TOKEN"] = "from-process" };

        var prepared = await PrepareAsync(collection, "r.yml", "ci", new VariableSources { ProcessEnvironment = n => process.GetValueOrDefault(n) });

        Assert.Equal("http://h.test/home/from-file/a # b/{{process.env.NOWHERE}}", prepared.Url);
        Assert.Equal("Bearer from-file", Header(prepared, "Authorization"));
        Assert.Equal("line one\nline two", Header(prepared, "X-Quoted"));
        Assert.Equal(["{{process.env.NOWHERE}} is sent as written: NOWHERE isn't in the collection's .env file or the environment INU runs in."], prepared.Notes);
    }

    [Fact]
    public async Task A_dot_env_file_is_read_as_dotenv_reads_it()
    {
        var values = DotEnv.Parse("A=1\r\nB = spaced value  \nexport C=c\nD=\"x\\ny\"\nE='single \\n kept'\nF=`back`\n# G=no\nH=a#b\nI=\nJ: colon\nK=\"multi\nline\"\nA=last\n");

        Assert.Equal("last", values["A"]);
        Assert.Equal("spaced value", values["B"]);
        Assert.Equal("c", values["C"]);
        Assert.Equal("x\ny", values["D"]);
        Assert.Equal("single \\n kept", values["E"]);
        Assert.Equal("back", values["F"]);
        Assert.False(values.ContainsKey("G"));
        Assert.Equal("a", values["H"]);
        Assert.Equal("", values["I"]);
        Assert.Equal("colon", values["J"]);
        Assert.Equal("multi\nline", values["K"]);
    }

    [Fact]
    public async Task An_environment_extends_its_parent_whose_own_names_it_replaces()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/base.yml", Env(("host", "base.test"), ("port", "80"), ("scheme", "http"))),
            ("environments/staging.yml", "name: staging\nextends: base\n" + Vars("", ("host", "staging.test"))),
            ("environments/staging-eu.yml", "name: staging-eu\nextends: staging\n" + Vars("", ("port", "8443"))),
            ("r.yml", Request("{{scheme}}://{{host}}:{{port}}/")));

        Assert.Equal("http://staging.test:8443/", (await PrepareAsync(collection, "r.yml", "staging-eu")).Url);
        Assert.Equal("http://base.test:80/", (await PrepareAsync(collection, "r.yml", "base")).Url);
    }

    [Fact]
    public async Task An_extends_that_can_t_be_followed_is_said_and_the_environment_s_own_variables_still_apply()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/orphan.yml", "name: orphan\nextends: gone\n" + Vars("", ("a", "1"))),
            ("environments/ping.yml", "name: ping\nextends: pong\n" + Vars("", ("a", "ping"))),
            ("environments/pong.yml", "name: pong\nextends: ping\n" + Vars("", ("b", "pong"))),
            ("environments/many.yml", "name: many\nextends:\n  - ping\n  - pong\n" + Vars("", ("a", "many"))),
            ("r.yml", Request("http://h.test/{{a}}")));

        var orphan = await PrepareAsync(collection, "r.yml", "orphan");
        var ping = await PrepareAsync(collection, "r.yml", "ping");
        var many = await PrepareAsync(collection, "r.yml", "many");

        Assert.Equal("http://h.test/1", orphan.Url);
        Assert.Equal(["The environment 'orphan' extends 'gone', which isn't one of the collection's environments, so nothing is inherited from it, as in Bruno."], orphan.Notes);
        Assert.Equal("http://h.test/ping", ping.Url);
        Assert.Equal(["The environments extend each other in a loop (ping → pong → ping), so INU stopped where it closes, as Bruno does."], ping.Notes);
        Assert.Equal("http://h.test/many", many.Url);
        Assert.Equal(["The environment 'many' extends a list ('ping' and 'pong'), which Bruno's CLI doesn't follow, so neither does INU: only its own variables are used."], many.Notes);
    }

    [Fact]
    public async Task A_secret_inherited_or_earlier_keeps_its_name_from_a_plain_variable_after_it_as_toVariablesMap_does()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/base.yml", "name: base\nvariables:\n  - secret: true\n    name: key\n"),
            ("environments/child.yml", "name: child\nextends: base\nvariables:\n  - name: key\n    value: plain\n"),
            ("r.yml", Request("http://h.test/[{{key}}]")));

        // The inherited secret comes first, so the child's plain variable of the same name is passed over.
        var prepared = await PrepareAsync(collection, "r.yml", "child");

        Assert.Equal("http://h.test/[]", prepared.Url);
        Assert.Equal(["key"], prepared.EmptySecrets);
    }

    [Fact]
    public async Task An_unknown_environment_names_the_ones_there_are()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/prod.yml", Env()),
            ("environments/local.yml", Env()),
            ("environments/notes.txt", "not an environment"),
            ("r.yml", Request("http://h.test/")));
        var none = await CollectionAsync(("opencollection.yml", Root), ("r.yml", Request("http://h.test/")));

        var (_, error) = await CollectionEnvironments.LoadAsync(collection, "staging", Disk, Token);
        var (_, noneError) = await CollectionEnvironments.LoadAsync(none, "staging", Disk, Token);

        Assert.Equal(["local", "prod"], CollectionEnvironments.Names(collection, Disk));
        Assert.Equal("The collection 'c' has no environment 'staging'. It has 'local' and 'prod'.", error);
        Assert.StartsWith("The collection 'c' has no environments: there are no .yml files in ", noneError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_environment_Bruno_can_t_read_is_a_located_error()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/bad.yml", "name: bad\nvariables:\n  - name: a\n    value: [1, 2]\n"),
            ("r.yml", Request("http://h.test/")));

        var (environment, error) = await CollectionEnvironments.LoadAsync(collection, "bad", Disk, Token);

        Assert.Null(environment);
        Assert.Contains("bad.yml, line 4, column 12: variables: a variable's value should be a single value, or a typed value with type: and data:.", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task External_secrets_are_named_as_not_fetched()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/vault.yml", "name: vault\nvariables: []\nexternalSecrets:\n  type: hashicorp-vault-server\n  variables:\n    - name: db\n      path: secret/db\n"),
            ("r.yml", Request("http://h.test/")));

        var prepared = await PrepareAsync(collection, "r.yml", "vault");

        Assert.Equal(["Bruno fetches db from hashicorp-vault-server. INU doesn't fetch external secrets, so they aren't defined."], prepared.Notes);
    }

    // ---- .bru collections ----

    [Fact]
    public async Task A_bru_collection_s_variables_and_environment_fill_in_as_its_YAML_twin_s_do()
    {
        var collection = await CollectionAsync(
            ("bruno.json", "{ \"version\": \"1\", \"name\": \"b\", \"type\": \"collection\" }"),
            ("collection.bru", "vars:pre-request {\n  who: collection\n  scheme: http\n}\n"),
            ("environments/local.bru", "vars {\n  host: localhost\n  ~off: x\n  @number\n  port: 08080\n  pem: '''\n    -----BEGIN-----\n    abc\n    -----END-----\n  '''\n}\nvars:secret [\n  token,\n  ~unused\n]\ncolor: #ff0000\n"),
            ("api/folder.bru", "meta {\n  name: api\n}\n\nvars:pre-request {\n  who: folder\n}\n"),
            ("api/r.bru", "meta {\n  name: r\n  type: http\n  seq: 1\n}\n\nget {\n  url: {{scheme}}://{{host}}:{{port}}/{{who}}/{{local}}/{{off}}\n  body: none\n  auth: none\n}\n\nheaders {\n  X-Pem: {{pem}}\n  X-Token: [{{token}}]\n}\n\nvars:pre-request {\n  ~who: disabled\n  @local: kept\n}\n"));

        var prepared = await PrepareAsync(collection, "api/r.bru", "local");

        Assert.Equal("http://localhost:8080/folder/kept/{{off}}", prepared.Url);
        Assert.Equal("-----BEGIN-----\nabc\n-----END-----", Header(prepared, "X-Pem"));
        Assert.Equal("[]", Header(prepared, "X-Token"));
        Assert.Equal(["off"], prepared.UndefinedVariables);
        Assert.Equal(["token"], prepared.EmptySecrets);
    }

    [Fact]
    public void A_bru_environment_is_read_as_Bruno_s_env_grammar_reads_it()
    {
        var text = "vars {\r\n  a: 1\r\n  @description('the b')\r\n  @boolean\r\n  b: true\r\n}\r\n\r\nvars:secret [ s1, @object\r\n  s2 ]\r\nvars {\r\n  c: three words  \r\n}\r\nextends: base\r\nvars:externalsecrets:aws-secrets-manager {\r\n  db: prod/db\r\n}\r\n";

        var (environment, error) = Inu.Core.Collections.Bru.BruEnvironmentReader.Read("/c/environments/prod.bru", text);

        Assert.Null(error);
        Assert.Equal("prod", environment!.Name);
        Assert.Equal(
            [
                new CollectionVariable("a", "1", true),
                new CollectionVariable("b", "true", true, VariableType.Boolean),
                new CollectionVariable("s1", "", true, Secret: true),
                new CollectionVariable("s2", "", true, VariableType.Json, Secret: true),
                new CollectionVariable("c", "three words", true),
            ],
            environment.Variables);
        Assert.Equal("base", environment.Extends);
        Assert.Equal("aws-secrets-manager", environment.ExternalSecretsType);
        Assert.Equal(["db"], environment.ExternalSecretNames);
    }

    [Theory]
    [InlineData("vars {\n  a: 1\n", 1, 6, "isn't closed")]
    [InlineData("vars {  \n  a: 1\n}\n", 1, 7, "Bruno expects 'name: value' here")]
    [InlineData("headers {\n  a: 1\n}\n", 1, 1, "'headers' isn't something Bruno reads in an environment file")]
    [InlineData("vars:secret [\n  a\n  b\n]\n", 3, 3, "Bruno expects ',' between the names")]
    public void A_bru_environment_Bruno_can_t_read_is_a_located_error(string text, int line, int column, string message)
    {
        var (environment, error) = Inu.Core.Collections.Bru.BruEnvironmentReader.Read("/c/environments/e.bru", text);

        Assert.Null(environment);
        Assert.Equal((line, column), (error!.Line, error.Column));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_orders_api_fixtures_send_the_same_request_with_their_local_environments()
    {
        var yaml = await OpenCollectionTests.OpenFixtureAsync("orders-api");
        var bru = await OpenCollectionTests.OpenFixtureAsync("bru-orders-api");

        var fromYaml = await PrepareAsync(yaml, Path.Combine("users", "create-user.yml"), "local");
        var fromBru = await PrepareAsync(bru, Path.Combine("users", "create-user.bru"), "local");

        Assert.Equal("http://localhost:8080/users?notify=true", fromYaml.Url);
        Assert.True(fromYaml.SendsSameAs(fromBru));

        // The Users folder's Bearer token is filled in since decision 130, and local doesn't set it.
        Assert.Equal(["token"], fromYaml.UndefinedVariables);
    }

    private static StoredVariables Globals(params CollectionVariable[] globals) => new() { Globals = globals };

    [Theory]
    // Decisions 125 and 126: INU's global variables are the lowest scope, below the collection.
    [InlineData(true, true, "environment")]
    [InlineData(true, false, "collection")]
    [InlineData(false, true, "environment")]
    [InlineData(false, false, "global")]
    public async Task A_global_variable_is_filled_in_below_the_collection_and_the_environment_and_above_nothing(bool inCollection, bool inEnvironment, string expected)
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + (inCollection ? "request:\n" + Vars("  ", ("who", "collection")) : "")),
            ("environments/local.yml", inEnvironment ? Env(("who", "environment")) : Env()),
            ("r.yml", Request("http://h.test/{{who}}/{{only}}/{{off}}")));
        var sources = new VariableSources
        {
            Stored = Globals(new CollectionVariable("who", "global", true), new CollectionVariable("only", "g-only", true), new CollectionVariable("off", "never", false)),
        };

        var prepared = await PrepareAsync(collection, "r.yml", "local", sources);

        Assert.Equal($"http://h.test/{expected}/g-only/{{{{off}}}}", prepared.Url);
        Assert.Equal(["off"], prepared.UndefinedVariables);
    }

    [Fact]
    public async Task A_global_variable_can_refer_to_a_collection_s_and_a_later_global_of_the_same_name_wins()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root + "request:\n" + Vars("  ", ("host", "h.test"))),
            ("r.yml", Request("{{base}}/{{v}}")));
        var sources = new VariableSources { Stored = Globals(new CollectionVariable("base", "http://{{host}}", true), new CollectionVariable("v", "first", true), new CollectionVariable("v", "second", true)) };

        Assert.Equal("http://h.test/second", (await PrepareAsync(collection, "r.yml", sources: sources)).Url);
    }

    [Fact]
    public async Task An_environment_s_secret_takes_the_value_typed_in_INU_for_that_collection_and_environment_and_a_value_given_for_the_run_replaces_it()
    {
        var collection = await CollectionAsync(
            ("opencollection.yml", Root),
            ("environments/prod.yml", "name: prod\nvariables:\n  - name: user\n    value: ada\n  - secret: true\n    name: token\n"),
            ("environments/staging.yml", "name: staging\nvariables:\n  - secret: true\n    name: token\n"),
            ("r.yml", Request("http://h.test/{{user}}", "  headers:\n    - name: Authorization\n      value: \"Bearer {{token}}\"\n")));
        var stored = StoredVariables.None
            .WithSecrets(collection.Directory + Path.DirectorySeparatorChar, "prod", [new("token", "typed-in-inu"), new("user", "not a secret, not used")])
            .WithSecrets("/another/collection", "staging", [new("token", "other collection's")]);

        var typed = await PrepareAsync(collection, "r.yml", "prod", new VariableSources { Stored = stored });
        var overridden = await PrepareAsync(collection, "r.yml", "prod", new VariableSources { Stored = stored, Overrides = [new("token", "for-this-run")] });
        var otherEnvironment = await PrepareAsync(collection, "r.yml", "staging", new VariableSources { Stored = stored });

        Assert.Equal("Bearer typed-in-inu", Header(typed, "Authorization"));
        // Only a secret takes a value kept in INU: the file's plain variables are the file's.
        Assert.Equal("http://h.test/ada", typed.Url);
        Assert.Empty(typed.EmptySecrets);
        Assert.Empty(typed.Notes);
        Assert.Equal("Bearer for-this-run", Header(overridden, "Authorization"));
        Assert.Equal("Bearer ", Header(otherEnvironment, "Authorization"));
        Assert.Equal(["token"], otherEnvironment.EmptySecrets);
    }

    [Fact]
    public async Task A_secret_global_with_no_value_is_sent_empty_without_being_called_an_environment_s_secret()
    {
        var collection = await CollectionAsync(("opencollection.yml", Root), ("r.yml", Request("http://h.test/x?k={{apiKey}}")));

        var prepared = await PrepareAsync(collection, "r.yml", sources: new VariableSources { Stored = Globals(new CollectionVariable("apiKey", "", true, Secret: true)) });

        Assert.Equal("http://h.test/x?k=", prepared.Url);
        Assert.Empty(prepared.EmptySecrets);
        Assert.Empty(prepared.Notes);
    }

    [Fact]
    public void Secrets_values_are_found_by_the_collection_s_folder_as_written_or_failing_that_by_the_one_that_matches_it_ignoring_case()
    {
        var stored = StoredVariables.None
            .WithSecrets("/work/API", "local", [new("token", "upper")])
            .WithSecrets("/work/api", "local", [new("token", "lower")])
            .WithSecrets("/work/Other/", "local", [new("token", "other")]);

        Assert.Equal("upper", stored.SecretsFor("/work/API", "local")["token"]);
        Assert.Equal("lower", stored.SecretsFor("/work/api", "local")["token"]);
        // Two that match ignoring case: neither is guessed at.
        Assert.Empty(stored.SecretsFor("/work/Api", "local"));
        Assert.Equal("other", stored.SecretsFor("/work/other", "local")["token"]);
        Assert.Empty(stored.SecretsFor("/work/API", "Local"));

        // Saving replaces only what was kept for exactly that folder; saving none removes the entry.
        var replaced = stored.WithSecrets("/work/Other/", "local", [new("token", "again"), new("blank", "")]);
        Assert.Equal(3, replaced.Secrets.Count);
        Assert.Equal(new Dictionary<string, string> { ["token"] = "again" }, replaced.SecretsFor("/work/other", "local"));
        Assert.Equal("lower", replaced.WithSecrets("/work/API", "local", [new("token", "")]).SecretsFor("/work/api", "local")["token"]);
        Assert.Equal(2, replaced.WithSecrets("/work/API", "local", [new("token", "")]).Secrets.Count);
    }
}
