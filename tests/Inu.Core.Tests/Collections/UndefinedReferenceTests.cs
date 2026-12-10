using Inu.Core.Collections;
using Inu.Core.Storage;
using static Inu.Core.Tests.History.HistoryTestKit;

namespace Inu.Core.Tests.Collections;

/// <summary>
/// M28 (decision 128): a collection tab marks each <c>{{reference}}</c> nothing sets where it's
/// written. What to mark is Core's: <see cref="PreparedRequest.UndefinedReferences"/> answers for any
/// field's text, and the names it marks are exactly the ones filling that text in reports undefined.
/// </summary>
public sealed class UndefinedReferenceTests
{
    private static readonly PhysicalFileSystem Disk = new();

    private const string Root = "opencollection: 1.0.0\ninfo:\n  name: c\n";

    /// <summary>
    /// A collection with each kind of reference: set (<c>host</c>), set to a value that refers to
    /// something unset (<c>base</c>), a loop (<c>a</c> and <c>b</c>), an object (<c>user</c>), an
    /// environment's secret with no value (<c>token</c>), and <c>.env</c>.
    /// </summary>
    private static Task<CollectionTree> MixedAsync(string url, string http = "") =>
        VariableTests.CollectionAsync(
            ("opencollection.yml", Root + """
                request:
                  variables:
                    - name: host
                      value: h.test
                    - name: base
                      value: "http://{{host}}:{{port}}"
                    - name: a
                      value: "{{b}}"
                    - name: b
                      value: "{{a}}"
                    - name: user
                      value:
                        type: object
                        data: '{ "id": 7 }'
                """),
            (".env", "FROM_FILE=yes\n"),
            ("environments/prod.yml", "name: prod\nvariables:\n  - name: region\n    value: eu\n  - secret: true\n    name: token\n"),
            ("r.yml", $"info:\n  name: r\n  type: http\n\nhttp:\n  method: GET\n  url: \"{url}\"\n{http}\n"));

    private static async Task<(PreparedRequest Prepared, VariableResolver Fresh)> PrepareAsync(CollectionTree collection, string? environment)
    {
        var sources = new VariableSources { ProcessEnvironment = name => name == "FROM_PROCESS" ? "yes" : null };
        if (environment is not null)
        {
            var (loaded, error) = await CollectionEnvironments.LoadAsync(collection, environment, Disk, Token);
            Assert.Null(error);
            sources = sources with { Environment = loaded };
        }

        var request = (CollectionRequest)collection.FindItem(Path.Combine(collection.Directory, "r.yml"))!;
        var result = await CollectionRequestPreparer.PrepareAsync(collection, request, Disk, sources, Token);
        Assert.Null(result.Error);
        var fresh = VariableResolver.For(collection, [], request, sources, DotEnv.Parse(await File.ReadAllTextAsync(Path.Combine(collection.Directory, ".env"), Token)));
        return (result.Request!, fresh);
    }

    [Theory]
    [InlineData("http://{{host}}/x", null)]
    [InlineData("{{base}}/users/{{id}}", null)]
    [InlineData("{{missing}} and {{missing}} again", null)]
    [InlineData("{{ host }} is the name ' host '", null)]
    [InlineData("{{a}} loops, {{$randomUUID}} is Bruno's, {{token}} is a secret", "prod")]
    [InlineData("{{region}} without the environment", null)]
    [InlineData("{{region}} with it", "prod")]
    [InlineData("{{user.id}} {{user.nope}} {{user}}", null)]
    [InlineData("{{process.env.FROM_FILE}} {{process.env.FROM_PROCESS}} {{process.env.NOWHERE}}", null)]
    [InlineData("{{unclosed} {{}} {{{x}}} {{y}}}", null)]
    [InlineData("no references at all", null)]
    public async Task The_marks_in_a_field_name_exactly_what_filling_it_in_reports_undefined(string text, string? environment)
    {
        var (prepared, fresh) = await PrepareAsync(await MixedAsync("http://h.test/"), environment);

        var marks = prepared.UndefinedReferences.In(text);
        fresh.Resolve(text);

        Assert.Equal(fresh.Undefined, marks.SelectMany(m => m.Undefined).Distinct());
    }

    [Fact]
    public async Task A_mark_covers_the_reference_as_written_braces_and_all_and_nothing_that_is_set()
    {
        var (prepared, _) = await PrepareAsync(await MixedAsync("http://h.test/"), null);
        const string text = "http://{{host}}/🐕/{{missing}}/{{ host }}?ünï={{process.env.NOWHERE}}";

        var marks = prepared.UndefinedReferences.In(text);

        Assert.Equal(["{{missing}}", "{{ host }}", "{{process.env.NOWHERE}}"], marks.Select(m => text.Substring(m.Start, m.Length)));
        Assert.Equal([["missing"], [" host "], ["process.env.NOWHERE"]], marks.Select(m => m.Undefined));
    }

    [Fact]
    public async Task A_variable_whose_value_refers_to_something_unset_is_marked_with_that_name()
    {
        var (prepared, _) = await PrepareAsync(await MixedAsync("http://h.test/"), null);

        var mark = Assert.Single(prepared.UndefinedReferences.In("{{base}}/x"));

        // {{base}} is set, but what it's filled in with still has {{port}} in it: the notes name port,
        // and {{base}} is where the request says it.
        Assert.Equal((0, 8), (mark.Start, mark.Length));
        Assert.Equal(["port"], mark.Undefined);
    }

    [Fact]
    public async Task Loops_generated_values_and_an_environment_s_empty_secret_aren_t_marked_because_each_is_said_otherwise()
    {
        var (prepared, _) = await PrepareAsync(await MixedAsync("http://h.test/"), "prod");

        Assert.Empty(prepared.UndefinedReferences.In("{{a}} {{b}} {{$randomUUID}} {{token}} {{region}} {{user.id}}"));
    }

    [Fact]
    public async Task Every_field_the_request_sends_marked_together_names_exactly_its_undefined_variables()
    {
        var collection = await MixedAsync(
            "{{base}}/orders/:id?q={{query}}",
            """
              params:
                - name: id
                  value: "{{orderId}}"
                  type: path
              headers:
                - name: "X-{{headerName}}"
                  value: "{{host}} {{headerValue}}"
                - name: X-Off
                  value: "{{onlyInADisabledRow}}"
                  disabled: true
              body:
                type: json
                data: '{"a": "{{inBody}}", "b": "{{host}}"}'
            """);

        var (prepared, _) = await PrepareAsync(collection, null);
        var request = (CollectionRequest)collection.FindItem(Path.Combine(collection.Directory, "r.yml"))!;
        string[] sentFields =
        [
            request.Url,
            .. request.Params.Where(p => p.Enabled && p.Kind == CollectionParamKind.Path).Select(p => p.Value),
            .. request.Headers.Where(h => h.Enabled).SelectMany(h => new[] { h.Name, h.Value }),
            request.Body.Data,
        ];

        var marked = sentFields.SelectMany(f => prepared.UndefinedReferences.In(f)).SelectMany(m => m.Undefined).Distinct();

        Assert.Equal(prepared.UndefinedVariables.Order(StringComparer.Ordinal), marked.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("onlyInADisabledRow", prepared.UndefinedVariables);
        Assert.Single(prepared.UndefinedReferences.In(request.Headers.Single(h => !h.Enabled).Value));
    }

    [Fact]
    public async Task A_request_prepared_with_an_environment_doesn_t_mark_what_the_environment_sets()
    {
        var collection = await MixedAsync("http://h.test/{{region}}");

        var (without, _) = await PrepareAsync(collection, null);
        var with = (await PrepareAsync(collection, "prod")).Prepared;

        Assert.Single(without.UndefinedReferences.In("{{region}}"));
        Assert.Empty(with.UndefinedReferences.In("{{region}}"));
    }

    [Fact]
    public async Task Asking_never_changes_what_the_request_reports_and_gives_the_same_marks_from_many_threads_at_once()
    {
        var (prepared, _) = await PrepareAsync(await MixedAsync("http://h.test/{{missing}}/{{token}}"), "prod");
        var line = string.Concat(Enumerable.Range(0, 200).Select(i => $"{{{{v{i % 50}}}}} {{{{host}}}} {{{{token}}}} {{{{base}}}} "));
        var expected = prepared.UndefinedReferences.In(line);

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => prepared.UndefinedReferences.In(line), Token)));

        Assert.Equal(400, expected.Count);
        Assert.All(results, r => Assert.Equal(expected, r));
        Assert.Equal(["missing"], prepared.UndefinedVariables);
        Assert.Equal(["token"], prepared.EmptySecrets);
    }

    [Fact]
    public void Nothing_is_marked_where_nothing_is_filled_in()
    {
        Assert.Empty(UndefinedReferences.None.In("{{anything}}"));
    }
}
