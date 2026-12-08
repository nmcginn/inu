using Inu.Cli.Open;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.Cli;

/// <summary>
/// Everything the CLI takes from the outside world. <c>Program</c> fills it from the real console,
/// environment, and DNS; tests fill it with memory streams, a fake TTY flag, a temporary
/// directory, and a fake resolver, so the whole CLI runs in-process (docs/ARCHITECTURE.md).
/// </summary>
public sealed class CliHost
{
    public required Stream Stdout { get; init; }

    public required Stream Stderr { get; init; }

    /// <summary>Read only for <c>@-</c> (a body or headers from stdin).</summary>
    public Stream Stdin { get; init; } = Stream.Null;

    /// <summary>True when stdout is a terminal, not a pipe or a file. Decides pretty-printing and the binary guard.</summary>
    public bool StdoutIsTerminal { get; init; }

    /// <summary>
    /// True when the terminal on stdout renders ANSI colour. <c>Program</c> sets it after turning on
    /// virtual-terminal processing on Windows; <c>NO_COLOR</c> and <c>TERM=dumb</c> are checked separately.
    /// </summary>
    public bool StdoutSupportsColor { get; init; }

    /// <summary>Reads an environment variable; <c>null</c> when unset.</summary>
    public Func<string, string?> GetEnvironmentVariable { get; init; } = _ => null;

    /// <summary>What relative paths in <c>-o</c>, <c>-d @file</c>, and <c>-H @file</c> resolve against.</summary>
    public required string WorkingDirectory { get; init; }

    public IHostResolver Resolver { get; init; } = new SystemHostResolver();

    /// <summary>
    /// Where history lives: the platform data directory (PLAN §4.4) from <c>Program</c>, a temporary
    /// directory in tests. <c>null</c> when the environment doesn't say where home is; sends then
    /// warn that nothing was saved.
    /// </summary>
    public required string? HistoryDirectory { get; init; }

    public IFileSystem FileSystem { get; init; } = new PhysicalFileSystem();

    /// <summary>
    /// The system's temporary directory (<c>TMPDIR</c>, or <c>TEMP</c> on Windows); a response body
    /// over 8 MB goes to a file in its <c>inu</c> folder (decision 70). Tests pass their own.
    /// </summary>
    public string TempDirectory { get; init; } = Path.GetTempPath();

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>
    /// Where a running INU listens for <c>inu open</c> (<c>OpenEndpoint</c>, decision 80): from
    /// <c>Program</c> the user's own, in tests a fresh one. <c>null</c> when there is none to
    /// reach, and <c>inu open</c> starts INU instead.
    /// </summary>
    public string? OpenEndpoint { get; init; }

    /// <summary>Which operating system's launch command <c>inu open</c> builds (decision 26).</summary>
    public HostPlatform Platform { get; init; } = HistoryLocation.CurrentPlatform;

    /// <summary>The folder inu runs from: <c>bin/</c> in an install, with INU in the folder above (decision 26).</summary>
    public string InuDirectory { get; init; } = AppContext.BaseDirectory;

    /// <summary>Starts the GUI and says why it couldn't; tests record the command instead.</summary>
    public Func<GuiLaunchCommand, CancellationToken, Task<string?>> LaunchGui { get; init; } = GuiLaunch.RunAsync;

    /// <summary>Called just before <c>inu open</c> hands an id over or starts INU: on Windows, lets INU come to the front.</summary>
    public Action? BeforeHandingOff { get; init; }
}
