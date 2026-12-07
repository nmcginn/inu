using System.Diagnostics;
using System.Text;
using Inu.Core;

namespace Inu.Cli.Tests;

/// <summary>
/// The in-process tests cover CliApp; these cover the real Main and its console wiring
/// by launching the built inu.dll as a separate process.
/// </summary>
public sealed class BuiltBinaryTests
{
    [Fact]
    public async Task The_built_inu_prints_its_version_to_stdout_and_exits_0()
    {
        var (exitCode, stdout, stderr) = await RunInuAsync("--version");

        Assert.Equal(0, exitCode);
        Assert.Equal(Encoding.UTF8.GetBytes($"inu {ProductInfo.Version}\n"), stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public async Task The_built_inu_exits_1_on_an_unknown_command()
    {
        var (exitCode, stdout, stderr) = await RunInuAsync("send");

        Assert.Equal(1, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("unknown command 'send'", Encoding.UTF8.GetString(stderr), StringComparison.Ordinal);
    }

    private static async Task<(int ExitCode, byte[] Stdout, byte[] Stderr)> RunInuAsync(params string[] args)
    {
        var inuDll = Path.Combine(AppContext.BaseDirectory, "inu.dll");
        Assert.True(File.Exists(inuDll), $"Expected the built CLI at {inuDll}.");

        // `dotnet test` sets DOTNET_HOST_PATH to the dotnet it is running under.
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath
            ? hostPath
            : "dotnet";

        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(inuDll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = Process.Start(start)!;
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        await Task.WhenAll(
            process.StandardOutput.BaseStream.CopyToAsync(stdout, timeout.Token),
            process.StandardError.BaseStream.CopyToAsync(stderr, timeout.Token),
            process.WaitForExitAsync(timeout.Token));
        return (process.ExitCode, stdout.ToArray(), stderr.ToArray());
    }
}
