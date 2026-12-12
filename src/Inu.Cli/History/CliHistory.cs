using Inu.Core.Auth;
using Inu.Core.Collections;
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
    /// this run; otherwise the GUI's keep-full-bodies setting, in the history database (decision
    /// 100), does.
    /// </summary>
    /// <remarks>
    /// The setting is read only when the record has a body over the cut, the one case it changes,
    /// so an ordinary send never reads it and a damaged setting is mentioned only when it mattered
    /// (decision 97). Before the GUI has moved an earlier INU's <c>settings.json</c> into the
    /// database, the file is read where it is; the CLI never writes either. Reading is never
    /// cancelled, like the save it belongs to; a setting that can't be read is the default, cut,
    /// plus the one warning line this returns.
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

        var settings = await new SettingsStore(options).ReadAsync(CancellationToken.None).ConfigureAwait(false);
        if (settings.Error is { } error && settings.Unread.Contains(SettingNames.KeepFullHistoryBodies))
        {
            return (store, $"{error} History kept the first 8 MB of this send's bodies over 8 MB; {FullBodiesVariable}=1 keeps them whole.");
        }

        return settings.Settings.KeepFullHistoryBodies
            ? (new HistoryStore(options with { KeepFullBodies = true }), null)
            : (store, null);
    }

    /// <summary>
    /// INU's global variables and the secrets' values typed in its window (decisions 126, 127), for
    /// <c>inu run</c>, read from the history database (or, before the GUI has moved it in, an earlier
    /// INU's <c>settings.json</c>, which holds none); never written. Nothing when there's no history
    /// directory or no database yet. A warning line when either can't be read, and the request is
    /// filled in without them.
    /// </summary>
    public static async Task<(StoredVariables Variables, string? Warning)> ReadVariablesAsync(CliHost host, CancellationToken cancellationToken)
    {
        if (host.HistoryDirectory is not { } directory)
        {
            return (StoredVariables.None, null);
        }

        var settings = await new SettingsStore(Options(directory, host)).ReadAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Error is { } error && (settings.Unread.Contains(SettingNames.GlobalVariables) || settings.Unread.Contains(SettingNames.EnvironmentSecrets)))
        {
            return (settings.Settings.Variables, $"{error} The request is filled in without INU's global variables or secrets' values that couldn't be read.");
        }

        return (settings.Settings.Variables, null);
    }

    /// <summary>
    /// The OAuth 2.0 profiles kept under Settings in INU's window (decision 132), for
    /// <c>inu send --oauth2-profile</c>; never written. None when there's no history directory or no
    /// database yet. When they can't be read, there are none and the error says why, for the caller
    /// to stop on: a request sent without the auth it asked for is a request the user didn't specify.
    /// </summary>
    public static async Task<(IReadOnlyList<OAuth2Profile> Profiles, string? Error)> ReadOAuth2ProfilesAsync(CliHost host, CancellationToken cancellationToken)
    {
        if (host.HistoryDirectory is not { } directory)
        {
            return ([], null);
        }

        var settings = await new SettingsStore(Options(directory, host)).ReadAsync(cancellationToken).ConfigureAwait(false);
        return settings.Error is { } error && settings.Unread.Contains(SettingNames.OAuth2Profiles)
            ? ([], error)
            : (settings.Settings.OAuth2Profiles, null);
    }

    /// <summary>
    /// Where <c>inu run</c> and <c>inu send --oauth2-profile</c> keep OAuth 2.0 tokens: the history database, shared with the window
    /// (decision 133). With <c>INU_NO_HISTORY</c> it reads them and keeps none, since that writes
    /// nothing to the database; with no history directory, there are none.
    /// </summary>
    public static IOAuth2TokenCache TokenCache(CliHost host)
    {
        if (host.HistoryDirectory is not { } directory)
        {
            return OAuth2TokenCaches.None;
        }

        var store = new OAuth2TokenStore(Options(directory, host), host.Time);
        return DisabledByEnvironment(host) ? OAuth2TokenCaches.ReadOnly(store) : store;
    }

    /// <summary><c>INU_NO_HISTORY</c> set to anything but empty or <c>0</c> turns saving off, for scripts and CI (PLAN §4.3).</summary>
    public static bool DisabledByEnvironment(CliHost host) =>
        host.GetEnvironmentVariable("INU_NO_HISTORY") is { Length: > 0 } value && value != "0";

    private static HistoryStoreOptions Options(string directory, CliHost host) =>
        new() { Directory = directory, FileSystem = host.FileSystem };
}
