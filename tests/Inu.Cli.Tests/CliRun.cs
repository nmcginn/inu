using System.Text;
using Inu.Cli;

namespace Inu.Cli.Tests;

/// <summary>Runs the CLI entry point in-process and captures exactly what it wrote.</summary>
internal sealed record CliRun(int ExitCode, byte[] StdoutBytes, byte[] StderrBytes)
{
    public string Stdout => Encoding.UTF8.GetString(StdoutBytes);

    public string Stderr => Encoding.UTF8.GetString(StderrBytes);

    public static CliRun Of(params string[] args)
    {
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        var exitCode = CliApp.Run(args, stdout, stderr);
        return new CliRun(exitCode, stdout.ToArray(), stderr.ToArray());
    }
}
