using Inu.Core;

namespace Inu.Cli.Tests;

/// <summary>Mistakes in an <c>inu send</c> command exit 1 before anything is sent, with one sentence that says what to change.</summary>
public sealed class UsageErrorTests
{
    [Fact]
    public async Task Send_without_a_url_says_one_is_needed()
    {
        var run = await CliRun.OfAsync("send", "-X", "POST");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: inu send needs a URL, for example: inu send https://api.example.com/health\n", run.Stderr);
    }

    [Fact]
    public async Task Two_urls_are_refused_naming_both()
    {
        var run = await CliRun.OfAsync("send", "http://a.test/", "http://b.test/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("'http://a.test/' and 'http://b.test/'", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-X", "-X needs a method, such as -X POST.")]
    [InlineData("--header", "--header needs a header, such as --header 'Accept: application/json'.")]
    [InlineData("-d", "-d needs a value: the body, or @file to read it from a file.")]
    [InlineData("-o", "-o needs a file name, such as -o body.json.")]
    [InlineData("-m", "-m needs a number of seconds, such as -m 30.")]
    [InlineData("-u", "-u needs a user and password, such as -u admin:secret.")]
    public async Task An_option_missing_its_value_says_what_value_it_takes(string option, string message)
    {
        var run = await CliRun.OfAsync("send", "http://localhost/", option);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal($"inu: {message}\n", run.Stderr);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1,5")]
    [InlineData("NaN")]
    [InlineData("1e400")]
    public async Task A_max_time_that_isnt_a_number_of_seconds_is_refused(string value)
    {
        var run = await CliRun.OfAsync("send", "-m", value, "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains($"-m takes a number of seconds, such as -m 30 or -m 2.5; got '{value}'.", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_header_without_a_colon_is_refused_without_echoing_what_might_be_a_token()
    {
        var run = await CliRun.OfAsync("send", "-H", "Bearer s3cr3t-t0ken", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("-H needs a colon between the header's name and value", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cr3t", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_header_with_nothing_before_its_colon_is_refused()
    {
        var run = await CliRun.OfAsync("send", "-H", ": value", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("-H has no header name before its colon", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_without_a_password_is_refused_because_inu_doesnt_prompt()
    {
        var run = await CliRun.OfAsync("send", "-u", "admin", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Equal("inu: -u needs the user and password together as one argument, user:password. inu doesn't prompt for a password.\n", run.Stderr);
    }

    [Fact]
    public async Task A_password_split_from_its_user_by_a_space_is_never_echoed()
    {
        var run = await CliRun.OfAsync("send", "-u", "admin", "hunter2", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("-u needs the user and password together", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Output_given_twice_is_refused_rather_than_guessing_which_one()
    {
        var run = await CliRun.OfAsync("send", "-o", "a.json", "-o", "b.json", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains("-o was given twice ('a.json' and 'b.json')", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-d")]
    [InlineData("--data-binary")]
    [InlineData("-H")]
    public async Task A_file_that_cant_be_read_is_named_with_the_option_that_wanted_it(string option)
    {
        var run = await CliRun.OfAsync("send", option, "@missing.txt", "http://localhost/");

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.Contains($"couldn't read 'missing.txt' for {option}", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("relative to the current directory", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ftp://example.test/file")]
    [InlineData("http://user:pass@example.test/")]
    public async Task A_url_the_engine_cant_send_is_a_usage_error_with_the_engines_reason(string url)
    {
        var run = await CliRun.OfAsync("send", url);

        Assert.Equal(ExitCodes.UsageError, run.ExitCode);
        Assert.StartsWith("inu: ", run.Stderr, StringComparison.Ordinal);
        Assert.Empty(run.StdoutBytes);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task Send_help_lists_every_supported_option_and_exits_0(string flag)
    {
        var run = await CliRun.OfAsync("send", flag);

        Assert.Equal(ExitCodes.Success, run.ExitCode);
        Assert.Empty(run.StderrBytes);
        foreach (var spec in Inu.Core.Curl.SendOptionTable.Supported)
        {
            Assert.Contains(spec.LongName, run.Stdout, StringComparison.Ordinal);
        }

        Assert.Contains($"User-Agent: inu/{ProductInfo.Version}", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_message_inu_send_can_print_is_ascii_so_a_legacy_windows_console_shows_it_intact()
    {
        var messages = Inu.Core.Curl.SendOptionTable.Unsupported.Values.Append(Inu.Cli.Send.SendCommand.Help);

        foreach (var message in messages)
        {
            Assert.True(System.Text.Ascii.IsValid(message), $"Not ASCII: {message}");
        }
    }
}
