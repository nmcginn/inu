using Inu.Core.Curl;

namespace Inu.Cli.Tests;

/// <summary>
/// Every curl option outside the subset is refused by name, with exit code 1, nothing sent, and
/// the nearest thing that works (decision 8). A silently ignored flag would send a request the
/// user didn't specify.
/// </summary>
public sealed class UnsupportedOptionTests(ServerFixture fixture)
{
    public static TheoryData<string> UnsupportedCurlOptions() => new(SendOptionTable.Unsupported.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(UnsupportedCurlOptions))]
    public async Task Each_unsupported_curl_option_fails_with_exit_1_naming_it_and_what_to_use_instead(string option)
    {
        var url = fixture.Server.Url("/echo");
        // An option that takes a value in curl gets one, so the refusal is about the option, not its value.
        var run = await CliRun.OfAsync("send", option, "value", url);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.StartsWith($"inu: {option} isn't supported. ", run.Stderr, StringComparison.Ordinal);
        Assert.Contains(SendOptionTable.Unsupported[option], run.Stderr, StringComparison.Ordinal);
        Assert.EndsWith(".\n", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_hint_points_somewhere_useful_and_none_suggests_weakening_TLS()
    {
        foreach (var (option, hint) in SendOptionTable.Unsupported)
        {
            Assert.True(hint.Length > 10, $"{option} has no real hint.");
            Assert.DoesNotContain("-k", hint, StringComparison.Ordinal);
            Assert.DoesNotContain("--insecure", hint, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void No_supported_option_is_also_listed_as_unsupported()
    {
        foreach (var spec in SendOptionTable.Supported)
        {
            Assert.DoesNotContain(spec.LongName, SendOptionTable.Unsupported.Keys);
            if (spec.Letter is char c)
            {
                Assert.DoesNotContain($"-{c}", SendOptionTable.Unsupported.Keys);
            }
        }
    }

    [Fact]
    public async Task Nothing_is_sent_when_an_option_is_refused()
    {
        var hits = 0;
        fixture.Server.Route("/unsupported-never-hit", context =>
        {
            Interlocked.Increment(ref hits);
            return Task.CompletedTask;
        });

        var run = await CliRun.OfAsync("send", "--cookie", "a=b", fixture.Server.Url("/unsupported-never-hit"));

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal(0, hits);
    }

    [Fact]
    public async Task An_unsupported_letter_inside_a_bundle_is_named_along_with_the_bundle()
    {
        var run = await CliRun.OfAsync("send", "-fsSL", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: -s (in '-fsSL') isn't supported. inu has no progress meter and always shows errors, so remove it.\n", run.Stderr);
    }

    [Theory]
    [InlineData("--hedaer", "Did you mean --header?")]
    [InlineData("--locaton", "Did you mean --location?")]
    [InlineData("--max-tme", "Did you mean --max-time?")]
    [InlineData("--compresed", "Did you mean --compressed?")]
    public async Task A_misspelled_long_option_suggests_the_closest_supported_one(string typo, string suggestion)
    {
        var run = await CliRun.OfAsync("send", typo, "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal($"inu: {typo} isn't supported. {suggestion}\n", run.Stderr);
    }

    [Theory]
    [InlineData("-l", "did you mean -L (--location)?")]
    [InlineData("-p", "forcing a tunnel for http:// isn't supported yet")]
    [InlineData("-K", "Write the options on the command line instead.")]
    public async Task A_short_option_is_case_sensitive_and_a_wrong_case_suggests_the_right_one(string option, string hint)
    {
        var run = await CliRun.OfAsync("send", option, "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains(hint, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_option_nobody_has_heard_of_points_to_help()
    {
        var run = await CliRun.OfAsync("send", "--frobnicate", "http://localhost/");

        Assert.Equal("inu: --frobnicate isn't supported. Run 'inu send --help' for the options inu supports.\n", run.Stderr);
    }

    [Fact]
    public async Task An_equals_sign_value_is_refused_with_curls_spelling_and_never_echoes_the_value()
    {
        var run = await CliRun.OfAsync("send", "--user=admin:hunter2", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: --user=<value> isn't understood: like curl, inu takes an option's value as the next argument. Write --user <user:password>.\n", run.Stderr);
        Assert.DoesNotContain("hunter2", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"name\":\"shiba\"}")]
    [InlineData("@body.json")]
    public async Task Curls_json_option_is_refused_by_name_pointing_to_d_and_to_inus_own_json_result(string data)
    {
        var run = await CliRun.OfAsync("send", "--json", data, "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.StartsWith("inu: --json isn't supported. curl's --json <data> isn't supported yet.", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("-H 'Content-Type: application/json' -H 'Accept: application/json'", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("--json-result", run.Stderr, StringComparison.Ordinal);
    }
}
