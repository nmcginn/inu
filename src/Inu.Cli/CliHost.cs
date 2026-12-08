using Inu.Core.Http;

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

    public TimeProvider Time { get; init; } = TimeProvider.System;
}
