using System.Text;
using Inu.Cli;
using Inu.Cli.Open;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;
using Inu.Testing;

namespace Inu.Cli.Tests;

/// <summary>What one in-process run of the CLI wrote, byte for byte, and how it exited.</summary>
internal sealed record CliRun(int ExitCode, byte[] StdoutBytes, byte[] StderrBytes)
{
    public string Stdout => Encoding.UTF8.GetString(StdoutBytes);

    public string Stderr => Encoding.UTF8.GetString(StderrBytes);

    /// <summary>A run with stdout piped, no stdin, and a loopback-only resolver.</summary>
    public static Task<CliRun> OfAsync(params string[] args) => Cli.Piped.RunAsync(args);

    public override string ToString() => $"exit {ExitCode}; stderr: {Stderr}";
}

/// <summary>
/// Runs <see cref="CliApp"/> in-process with the outside world faked: memory streams for stdout,
/// stderr, and stdin, a TTY flag, environment variables, a working directory, and a resolver
/// that never leaves the machine.
/// </summary>
internal sealed record Cli
{
    public static Cli Piped { get; } = new();

    /// <summary>stdout is a terminal that renders colour, as in an interactive shell.</summary>
    public static Cli Terminal { get; } = new() { StdoutIsTerminal = true, StdoutSupportsColor = true };

    public bool StdoutIsTerminal { get; init; }

    public bool StdoutSupportsColor { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    public byte[] Stdin { get; init; } = [];

    /// <summary>Replaces <see cref="Stdin"/> with a stream of the test's own.</summary>
    public Stream? StdinStream { get; init; }

    /// <summary>Where relative paths resolve; a fresh empty directory when not set.</summary>
    public string? WorkingDirectory { get; init; }

    public IHostResolver Resolver { get; init; } = FakeHostResolver.Loopback();

    /// <summary>
    /// Where history goes. A fresh empty directory for each run when not set, so no test ever
    /// writes to the real data directory; set it to share one history across runs.
    /// </summary>
    public string? HistoryDirectory { get; init; }

    /// <summary>Set to <c>true</c> to run with no history directory at all, as when HOME is unset.</summary>
    public bool NoHistoryDirectory { get; init; }

    public IFileSystem FileSystem { get; init; } = new PhysicalFileSystem();

    /// <summary>
    /// The system temporary directory the run sees; a body over 8 MB spills into its <c>inu</c>
    /// folder (decision 70). A fresh empty directory for each run when not set, never the real one.
    /// </summary>
    public string? SystemTempDirectory { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>Where <c>inu open</c> looks for a running INU: a fresh endpoint nothing listens on when not set, never the user's own.</summary>
    public string? OpenEndpoint { get; init; }

    /// <summary>The platform whose launch command <c>inu open</c> builds; the running one when not set.</summary>
    public HostPlatform? Platform { get; init; }

    public string InuDirectory { get; init; } = "/opt/INU/bin";

    /// <summary>What starting INU does. Never a real launch unless a test asks for one: by default it fails, naming itself.</summary>
    public Func<GuiLaunchCommand, CancellationToken, Task<string?>> LaunchGui { get; init; } =
        (command, _) => Task.FromResult<string?>($"the test didn't expect INU to be started ({command}).");

    public Task<CliRun> RunAsync(params string[] args) => RunAsync(TestContext.Current.CancellationToken, args);

    public async Task<CliRun> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        using var stdin = StdinStream ?? new MemoryStream(Stdin);
        var host = new CliHost
        {
            Stdout = stdout,
            Stderr = stderr,
            Stdin = stdin,
            StdoutIsTerminal = StdoutIsTerminal,
            StdoutSupportsColor = StdoutSupportsColor,
            GetEnvironmentVariable = name => Environment.GetValueOrDefault(name),
            WorkingDirectory = WorkingDirectory ?? TempDirectory.CreateEmpty(),
            Resolver = Resolver,
            HistoryDirectory = NoHistoryDirectory ? null : HistoryDirectory ?? TempDirectory.CreateEmpty(),
            FileSystem = FileSystem,
            TempDirectory = SystemTempDirectory ?? TempDirectory.CreateEmpty(),
            Time = Time,
            OpenEndpoint = OpenEndpoint ?? Inu.Testing.HandoffPipes.UniqueEndpoint(),
            Platform = Platform ?? HistoryLocation.CurrentPlatform,
            InuDirectory = InuDirectory,
            LaunchGui = LaunchGui,
        };
        var exitCode = await CliApp.RunAsync(args, host, cancellationToken);
        return new CliRun(exitCode, stdout.ToArray(), stderr.ToArray());
    }
}

internal static class TempDirectory
{
    /// <summary>This test process's directory; <see cref="ServerFixture"/> deletes it when the run ends.</summary>
    public static readonly string Root =
        Path.Combine(Path.GetTempPath(), "inu-cli-tests", System.Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>A new empty directory under <see cref="Root"/>. Tests never write anywhere else.</summary>
    public static string CreateEmpty()
    {
        var path = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
