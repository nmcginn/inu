using System.Text;
using Inu.Core;

namespace Inu.Cli.Tests;

public sealed class VersionAndHelpTests
{
    [Fact]
    public void Version_flag_prints_exactly_the_version_line_to_stdout_and_exits_0()
    {
        var run = CliRun.Of("--version");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(Encoding.UTF8.GetBytes($"inu {ProductInfo.Version}\n"), run.StdoutBytes);
        Assert.Empty(run.StderrBytes);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_prints_usage_to_stdout_and_exits_0(string flag)
    {
        var run = CliRun.Of(flag);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("inu --version", run.Stdout, StringComparison.Ordinal);
        Assert.Empty(run.StderrBytes);
    }

    [Fact]
    public void Output_has_no_byte_order_mark_and_no_carriage_returns()
    {
        var run = CliRun.Of("--help");

        Assert.NotEqual(0xEF, run.StdoutBytes[0]);
        Assert.DoesNotContain((byte)'\r', run.StdoutBytes);
    }

    [Fact]
    public void No_arguments_is_a_usage_error_that_prints_usage_to_stderr_and_exits_1()
    {
        var run = CliRun.Of();

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("inu --help", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_command_is_refused_by_name_with_exit_code_1()
    {
        var run = CliRun.Of("send", "http://[::1]:8080/");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("inu: unknown command 'send'. Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Fact]
    public void An_unknown_option_is_refused_by_name_with_exit_code_1()
    {
        var run = CliRun.Of("--verison");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Equal("inu: unknown option '--verison'. Run 'inu --help' to see what is supported.\n", run.Stderr);
    }

    [Fact]
    public void Extra_arguments_after_version_are_refused_by_name_rather_than_ignored()
    {
        var run = CliRun.Of("--version", "--json");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.StdoutBytes);
        Assert.Contains("'--json'", run.Stderr, StringComparison.Ordinal);
    }
}
