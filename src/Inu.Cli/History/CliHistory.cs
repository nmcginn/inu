using Inu.Core.History;

namespace Inu.Cli.History;

/// <summary>The history store as the CLI opens it: the host's directory, file system, and secret store, with PLAN §4.4's defaults.</summary>
internal static class CliHistory
{
    /// <summary>Why there is no store when the environment doesn't name a home directory.</summary>
    public const string NoDirectory =
        "couldn't find a directory for history: set HOME (LOCALAPPDATA on Windows) to the directory INU should keep it under.";

    public static HistoryStore? Open(CliHost host) =>
        host.HistoryDirectory is { } directory
            ? new HistoryStore(new HistoryStoreOptions { Directory = directory, FileSystem = host.FileSystem, Secrets = host.Secrets })
            : null;

    /// <summary><c>INU_NO_HISTORY</c> set to anything but empty or <c>0</c> turns saving off, for scripts and CI (PLAN §4.3).</summary>
    public static bool DisabledByEnvironment(CliHost host) =>
        host.GetEnvironmentVariable("INU_NO_HISTORY") is { Length: > 0 } value && value != "0";
}
