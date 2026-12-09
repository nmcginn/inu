using Inu.Core.History;
using Inu.Core.Settings;

namespace Inu.Cli.History;

/// <summary>The history store as the CLI opens it: the host's directory and file system, with PLAN §4.4's defaults.</summary>
internal static class CliHistory
{
    /// <summary>Why there is no store when the environment doesn't name a home directory.</summary>
    public const string NoDirectory =
        "couldn't find a directory for history: set HOME (LOCALAPPDATA on Windows) to the directory INU should keep it under.";

    private const string FullBodiesVariable = "INU_HISTORY_FULL_BODIES";

    /// <summary>The store for reading history, where keeping bodies whole plays no part.</summary>
    public static HistoryStore? Open(CliHost host) =>
        host.HistoryDirectory is { } directory ? new HistoryStore(Options(directory, host)) : null;

    /// <summary>
    /// The store to save <paramref name="record"/> into, keeping bodies over 8 MB whole when the
    /// user asked to (decision 64): <c>INU_HISTORY_FULL_BODIES</c>, set and not empty, decides for
    /// this run; otherwise the GUI's <c>keepFullHistoryBodies</c> in <c>settings.json</c> does.
    /// </summary>
    /// <remarks>
    /// The file is read only when the record has a body over the cut, the one case the setting
    /// changes, so an ordinary send never touches it and a damaged file is mentioned only when it
    /// mattered (decision 97). Reading it is never cancelled, like the save it belongs to; a file
    /// that can't be read is the default, cut, plus the one warning line this returns.
    /// </remarks>
    public static async Task<(HistoryStore? Store, string? Warning)> OpenForSaveAsync(CliHost host, HistoryRecord record)
    {
        if (host.HistoryDirectory is not { } directory)
        {
            return (null, null);
        }

        var options = Options(directory, host);
        if (host.GetEnvironmentVariable(FullBodiesVariable) is { Length: > 0 } value)
        {
            return (new HistoryStore(options with { KeepFullBodies = value != "0" }), null);
        }

        var store = new HistoryStore(options);
        if (!store.HasBodyOverCut(record))
        {
            return (store, null);
        }

        var settings = await new SettingsStore(directory, host.FileSystem).LoadAsync(CancellationToken.None).ConfigureAwait(false);
        if (settings.Error is { } error)
        {
            return (store, $"{error} History kept the first 8 MB of this send's bodies over 8 MB; {FullBodiesVariable}=1 keeps them whole.");
        }

        return settings.Settings.KeepFullHistoryBodies
            ? (new HistoryStore(options with { KeepFullBodies = true }), null)
            : (store, null);
    }

    /// <summary><c>INU_NO_HISTORY</c> set to anything but empty or <c>0</c> turns saving off, for scripts and CI (PLAN §4.3).</summary>
    public static bool DisabledByEnvironment(CliHost host) =>
        host.GetEnvironmentVariable("INU_NO_HISTORY") is { Length: > 0 } value && value != "0";

    private static HistoryStoreOptions Options(string directory, CliHost host) =>
        new() { Directory = directory, FileSystem = host.FileSystem };
}
