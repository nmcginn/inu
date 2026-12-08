using System.Text;
using Inu.Core;

namespace Inu.Cli.Tests;

public sealed class VersionAndHelpTests
{
    [Fact]
    public async Task Version_flag_prints_exactly_the_version_line_to_stdout_and_exits_0()
    {
        var run = await CliRun.OfAsync("--version");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(Encoding.UTF8.GetBytes($"inu {ProductInfo.Version}\n"), run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public async Task Help_prints_usage_to_stdout_and_exits_0(string flag)
    {
        var run = await CliRun.OfAsync(flag);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("inu --version", run.Stdout, StringComparison.Ordinal);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public async Task Output_has_no_byte_order_mark_and_no_carriage_returns()
    {
        var run = await CliRun.OfAsync("--help");

        Assert.NotEqual(0xEF, run.StdoutBytes[0]);
        Assert.DoesNotContain((byte)'\r', run.StdoutBytes);
    }

    [Fact]
    public async Task No_arguments_is_a_usage_error_that_prints_usage_to_stderr_and_exits_1()
    {
        var run = await CliRun.OfAsync();

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("inu --help", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_command_is_refused_by_name_with_exit_code_1()
    {
        var run = await CliRun.OfAsync("frobnicate", "http://[::1]:8080/");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("inu: unknown command 'frobnicate'. Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Theory]
    [InlineData("sned")]
    [InlineData("semd")]
    public async Task A_mistyped_command_suggests_the_one_it_is_closest_to(string typo)
    {
        var run = await CliRun.OfAsync(typo, "http://localhost/");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal($"inu: unknown command '{typo}'. Did you mean 'send'? Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Fact]
    public async Task Help_lists_the_open_command()
    {
        var run = await CliRun.OfAsync("--help");

        Assert.Contains("inu open [id]", run.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("opne")]
    [InlineData("opem")]
    public async Task A_mistyped_open_suggests_open(string typo)
    {
        var run = await CliRun.OfAsync(typo);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal($"inu: unknown command '{typo}'. Did you mean 'open'? Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Fact]
    public async Task Help_lists_the_send_command()
    {
        var run = await CliRun.OfAsync("--help");

        Assert.Contains("inu send [options] <url>", run.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_option_is_refused_by_name_with_exit_code_1()
    {
        var run = await CliRun.OfAsync("--verison");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("inu: unknown option '--verison'. Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Fact]
    public async Task Extra_arguments_after_version_are_refused_by_name_rather_than_ignored()
    {
        var run = await CliRun.OfAsync("--version", "--json");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("'--json'", run.Stderr, StringComparison.Ordinal);
    }
}
