using System.Buffers;
using System.Text;
using System.Text.Json;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Inu.Core.Settings;

/// <summary>What the user has chosen in INU's settings. The defaults are what a fresh install does.</summary>
public sealed record AppSettings
{
    public static AppSettings Default { get; } = new();

    /// <summary>
    /// Keep history bodies over 8 MB whole instead of cutting them (PLAN §4.4): the GUI's half of
    /// decision 55. It changes only what history keeps, never what is sent or shown.
    /// </summary>
    public bool KeepFullHistoryBodies { get; init; }

    /// <summary>
    /// The collection folders open in the GUI, in the order they were opened, so they open again
    /// the next time INU starts (decision 84).
    /// </summary>
    public IReadOnlyList<string> OpenCollections { get; init; } = [];

    /// <summary>How the GUI chooses its proxy (decision 100): the environment, <see cref="Proxy"/> always, or none.</summary>
    public ProxyMode ProxyMode { get; init; } = ProxyMode.Environment;

    /// <summary>
    /// The address the GUI uses for every URL when <see cref="ProxyMode"/> is
    /// <see cref="ProxyMode.Always"/>, as the user typed it, kept under the other modes so switching
    /// back doesn't lose it. It may hold the proxy's credentials (<c>http://user:password@host:port</c>),
    /// stored as typed (decision 100).
    /// </summary>
    public string Proxy { get; init; } = "";

    /// <summary>Whether the GUI follows the operating system's light or dark look, or always uses one.</summary>
    public ThemePreference Theme { get; init; } = ThemePreference.System;

    /// <summary>How much room the GUI gives its controls (decision 150): compact, the default, or comfortable.</summary>
    public DensityPreference Density { get; init; } = DensityPreference.Compact;

    /// <summary>
    /// The environment chosen for each collection in the GUI, by the collection's folder (decision
    /// 127); a collection with none chosen isn't in it. <c>inu run</c> takes its environment from
    /// <c>--env</c> instead, as Bruno's CLI does.
    /// </summary>
    public IReadOnlyDictionary<string, string> ChosenEnvironments { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// INU's global variables and the values typed for environments' secrets (decisions 126, 127),
    /// kept as typed (decision 100), and read by <c>inu run</c> too.
    /// </summary>
    public StoredVariables Variables { get; init; } = StoredVariables.None;

    /// <summary>
    /// The OAuth 2.0 profiles <c>inu send --oauth2-profile</c> names, in the order they were added,
    /// their secrets kept as typed (decision 132), edited in the window and read by the CLI.
    /// </summary>
    public IReadOnlyList<OAuth2Profile> OAuth2Profiles { get; init; } = [];

    public bool Equals(AppSettings? other) =>
        other is not null
        && KeepFullHistoryBodies == other.KeepFullHistoryBodies
        && OpenCollections.SequenceEqual(other.OpenCollections, StringComparer.Ordinal)
        && ProxyMode == other.ProxyMode
        && string.Equals(Proxy, other.Proxy, StringComparison.Ordinal)
        && Theme == other.Theme
        && Density == other.Density
        && ChosenEnvironments.Count == other.ChosenEnvironments.Count
        && ChosenEnvironments.All(c => other.ChosenEnvironments.TryGetValue(c.Key, out var name) && string.Equals(c.Value, name, StringComparison.Ordinal))
        && Variables.Equals(other.Variables)
        && OAuth2Profiles.SequenceEqual(other.OAuth2Profiles);

    public override int GetHashCode() => HashCode.Combine(KeepFullHistoryBodies, OpenCollections.Count, ProxyMode, Proxy, Theme, Density, ChosenEnvironments.Count, HashCode.Combine(Variables, OAuth2Profiles.Count));
}

/// <summary>
/// The settings, why some or all of them couldn't be read when they couldn't (their defaults are
/// used then), and what happened to an earlier INU's <c>settings.json</c> when this load moved it in.
/// </summary>
public sealed record SettingsLoadResult(AppSettings Settings, string? Error)
{
    /// <summary>Said once, by the load that moved <c>settings.json</c> into the database; otherwise <c>null</c>.</summary>
    public string? Notice { get; init; }

    /// <summary>
    /// The settings (by their <see cref="SettingNames"/>) that couldn't be read and are at their
    /// defaults: every one when the database or the file couldn't be, none when <see cref="Error"/> is <c>null</c>.
    /// </summary>
    public IReadOnlyCollection<string> Unread { get; init; } = [];

    /// <summary>
    /// The settings as stored when they were read, for <see cref="SettingsStore.SaveAsync(AppSettings, SettingsBaseline, CancellationToken)"/>:
    /// a setting that couldn't be read differs from anything saved, so the next save replaces it, and
    /// when the database couldn't be read at all, only the settings changed from the defaults are written.
    /// </summary>
    public SettingsBaseline Baseline { get; init; } = SettingsBaseline.None;
}

/// <summary>
/// The settings rows as one INU last read or wrote them. A save given it writes only the rows that
/// differ, so two INUs running at once don't put back each other's older settings, and a start
/// that couldn't read the database doesn't write the defaults over every setting (decision 151).
/// </summary>
public sealed class SettingsBaseline
{
    internal SettingsBaseline(IReadOnlyDictionary<string, string> rows) => Rows = rows;

    /// <summary>Nothing known to be stored: a save writes every setting.</summary>
    public static SettingsBaseline None { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>Each setting's JSON as stored, by its <see cref="SettingNames"/>.</summary>
    internal IReadOnlyDictionary<string, string> Rows { get; }
}

/// <summary>Why a save failed, or <c>null</c>; and the baseline for the next save, which is the one given when nothing was written.</summary>
public sealed record SettingsSaveResult(string? Error, SettingsBaseline Baseline);

/// <summary>Each setting's name in the database (decision 100), as it was in <c>settings.json</c> (decision 58).</summary>
public static class SettingNames
{
    public const string KeepFullHistoryBodies = "keepFullHistoryBodies";
    public const string OpenCollections = "openCollections";
    public const string ProxyMode = "proxyMode";
    public const string Proxy = "proxy";
    public const string Theme = "theme";
    public const string Density = "density";
    public const string ChosenEnvironments = "chosenEnvironments";
    public const string GlobalVariables = "globalVariables";
    public const string EnvironmentSecrets = "environmentSecrets";
    public const string OAuth2Profiles = "oauth2Profiles";

    /// <summary>Every setting this version knows.</summary>
    public static IReadOnlyCollection<string> All { get; } = [KeepFullHistoryBodies, OpenCollections, ProxyMode, Proxy, Theme, Density, ChosenEnvironments, GlobalVariables, EnvironmentSecrets, OAuth2Profiles];
}

/// <summary>
/// INU's settings, in the <c>settings</c> table of the SQLite database history uses (decision 100),
/// one row per setting with its value as JSON text. History's retention never touches the table.
/// </summary>
/// <remarks>
/// <para>
/// Saving writes only the settings this version knows, so rows a newer INU added survive. The
/// table is created by the first save, with <c>IF NOT EXISTS</c>, and the schema version stays 1,
/// so an INU from before decision 100 still reads and writes the same history.
/// </para>
/// <para>
/// An earlier INU kept settings in <c>settings.json</c> beside the database (decision 58).
/// <see cref="LoadAsync"/> moves that file in once, the first time the database has no settings,
/// and deletes it; <see cref="ReadAsync"/>, the CLI's, reads it where it is until then. Expected
/// failures are values.
/// </para>
/// </remarks>
public sealed class SettingsStore
{
    /// <summary>Where settings lived before decision 100.</summary>
    public const string LegacyFileName = "settings.json";

    private const string KeepFullHistoryBodiesName = SettingNames.KeepFullHistoryBodies;
    private const string OpenCollectionsName = SettingNames.OpenCollections;
    private const string ProxyModeName = SettingNames.ProxyMode;
    private const string ProxyName = SettingNames.Proxy;
    private const string ThemeName = SettingNames.Theme;
    private const string DensityName = SettingNames.Density;
    private const string ChosenEnvironmentsName = SettingNames.ChosenEnvironments;
    private const string GlobalVariablesName = SettingNames.GlobalVariables;
    private const string EnvironmentSecretsName = SettingNames.EnvironmentSecrets;
    private const string OAuth2ProfilesName = SettingNames.OAuth2Profiles;

    private const string CreateTable =
        "CREATE TABLE IF NOT EXISTS settings (name TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL) WITHOUT ROWID;";

    private const string Upsert =
        "INSERT INTO settings (name, value) VALUES ($name, $value) ON CONFLICT (name) DO UPDATE SET value = excluded.value";

    private readonly HistoryStoreOptions _options;
    private readonly HistoryStore _history;

    public SettingsStore(HistoryStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _history = new HistoryStore(options);
    }

    /// <summary>The database the settings are in: history's.</summary>
    public string DatabasePath => _history.DatabasePath;

    /// <summary>An earlier INU's <c>settings.json</c>, read in once and then deleted.</summary>
    public string LegacyFilePath => Path.Join(_options.Directory, LegacyFileName);

    private IFileSystem FileSystem => _options.FileSystem;

    /// <summary>
    /// The GUI's load: the saved settings, or the defaults when there are none or they can't be
    /// read. The first time the database has no settings and an earlier INU's <c>settings.json</c>
    /// is there, it is moved in, in one transaction that a second INU starting at the same time
    /// waits for and then finds done, and deleted.
    /// </summary>
    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        var (read, legacyFile) = await ReadDatabaseThenLookForLegacyFileAsync(cancellationToken).ConfigureAwait(false);
        if (!legacyFile)
        {
            return read.Result;
        }

        return read.Failure is { } failure
            ? await FromLegacyFileMeanwhileAsync(failure, cancellationToken).ConfigureAwait(false)
            : await ImportAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The CLI's read, which never writes: the database's settings, or, before the GUI has moved it
    /// in, an earlier INU's <c>settings.json</c> read where it is.
    /// </summary>
    public async Task<SettingsLoadResult> ReadAsync(CancellationToken cancellationToken)
    {
        var (read, legacyFile) = await ReadDatabaseThenLookForLegacyFileAsync(cancellationToken).ConfigureAwait(false);
        if (!legacyFile)
        {
            return read.Result;
        }

        if (read.Failure is { } failure)
        {
            return await FromLegacyFileMeanwhileAsync(failure, cancellationToken).ConfigureAwait(false);
        }

        var legacy = await ReadLegacyFileAsync(cancellationToken).ConfigureAwait(false);
        if (legacy.Error is not null && !FileSystem.FileExists(LegacyFilePath))
        {
            // The GUI moved the file in between finding it and reading it: its settings are in the
            // database now, since the move commits before it deletes the file.
            var moved = await ReadDatabaseAsync(cancellationToken).ConfigureAwait(false);
            if (moved.Found)
            {
                return moved.Result;
            }
        }

        return new SettingsLoadResult(legacy.Settings, legacy.Error) { Unread = legacy.Error is null ? [] : SettingNames.All };
    }

    /// <summary>
    /// The database's settings, and whether an earlier INU's <c>settings.json</c> is still there to
    /// be used, which it is only when the database has none.
    /// </summary>
    /// <remarks>
    /// Another INU can move the file in and delete it after the database was read and before the
    /// file is looked for. The move commits before the file is deleted, so a file found missing
    /// after an empty read means the database is read again; without that, a second INU starting
    /// with the first would start with the defaults.
    /// </remarks>
    private async Task<(DatabaseRead Read, bool LegacyFile)> ReadDatabaseThenLookForLegacyFileAsync(CancellationToken cancellationToken)
    {
        var read = await ReadDatabaseAsync(cancellationToken).ConfigureAwait(false);
        if (read.Found)
        {
            return (read, false);
        }

        if (FileSystem.FileExists(LegacyFilePath))
        {
            return (read, true);
        }

        return read.Failure is null
            ? (await ReadDatabaseAsync(cancellationToken).ConfigureAwait(false), false)
            : (read, false);
    }

    /// <summary>
    /// The database can't be read or written, and an earlier INU's <c>settings.json</c> is still
    /// there: its settings are used where it is, said after <paramref name="failure"/>, and it is
    /// kept, to be moved in by the first start that can.
    /// </summary>
    private async Task<SettingsLoadResult> FromLegacyFileMeanwhileAsync(string failure, CancellationToken cancellationToken)
    {
        var legacy = await ReadLegacyFileAsync(cancellationToken).ConfigureAwait(false);
        return new SettingsLoadResult(
            legacy.Settings,
            legacy.Error is { } error ? $"{failure} {error}" : $"{failure} The settings in '{LegacyFilePath}' are in use meanwhile.")
        {
            Unread = legacy.Error is null ? [] : SettingNames.All,
        };
    }

    /// <summary>
    /// Writes every setting this version knows, in one transaction, leaving any others alone.
    /// Returns why it failed, or <c>null</c>.
    /// </summary>
    public async Task<string?> SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return await WriteRowsAsync(Rows(settings), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the settings that differ from <paramref name="since"/>, what this INU last read or
    /// wrote, leaving every other row as another INU may have left it since (decision 151). Nothing
    /// changed writes nothing.
    /// </summary>
    public async Task<SettingsSaveResult> SaveAsync(AppSettings settings, SettingsBaseline since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(since);
        var changed = Rows(settings).Where(r => !since.Rows.TryGetValue(r.Name, out var stored) || stored != r.Json).ToList();
        if (changed.Count == 0)
        {
            return new SettingsSaveResult(null, since);
        }

        if (await WriteRowsAsync(changed, cancellationToken).ConfigureAwait(false) is { } error)
        {
            return new SettingsSaveResult(error, since);
        }

        var next = new Dictionary<string, string>(since.Rows, StringComparer.Ordinal);
        foreach (var (name, json) in changed)
        {
            next[name] = json;
        }

        return new SettingsSaveResult(null, new SettingsBaseline(next));
    }

    /// <summary>The baseline of settings just written whole.</summary>
    private static SettingsBaseline BaselineOf(AppSettings settings) =>
        new(Rows(settings).ToDictionary(r => r.Name, r => r.Json, StringComparer.Ordinal));

    private async Task<string?> WriteRowsAsync(IReadOnlyList<(string Name, string Json)> rows, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _history.OpenForWriteAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction(deferred: false);
            await WriteAsync(connection, transaction, rows, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            return $"couldn't save settings to '{DatabasePath}': {_history.Describe(e)}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return $"saving settings to '{DatabasePath}' was cancelled.";
        }
    }

    private sealed record DatabaseRead(SettingsLoadResult Result, bool Found, string? Failure);

    /// <summary>The settings rows, when there are any. A database that can't be read is the defaults and why.</summary>
    private async Task<DatabaseRead> ReadDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _history.OpenForReadAsync(cancellationToken).ConfigureAwait(false);
            // No settings stored reads as the defaults, so a save writes only what differs from them.
            var none = new DatabaseRead(new SettingsLoadResult(AppSettings.Default, null) { Baseline = BaselineOf(AppSettings.Default) }, Found: false, Failure: null);
            if (connection is null)
            {
                return none;
            }

            var rows = await ReadRowsAsync(connection, transaction: null, cancellationToken).ConfigureAwait(false);
            return rows.Count == 0 ? none : new DatabaseRead(FromRows(rows), Found: true, Failure: null);
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            var failure = $"couldn't read settings from '{DatabasePath}': {_history.Describe(e)}";
            // Not what's stored, but what this INU now shows: a change is written alone, never the
            // defaults over every setting the database may well still hold.
            return new DatabaseRead(
                new SettingsLoadResult(AppSettings.Default, $"{failure} The defaults are in use.") { Unread = SettingNames.All, Baseline = BaselineOf(AppSettings.Default) },
                Found: false,
                Failure: failure);
        }
    }

    /// <summary>
    /// Moves <c>settings.json</c> into the database under the write lock, unless another INU did
    /// while this one waited for it, then deletes the file. A file that can't be read gives the
    /// defaults, which are written so it is never read again.
    /// </summary>
    private async Task<SettingsLoadResult> ImportAsync(CancellationToken cancellationToken)
    {
        LegacyRead legacy;
        try
        {
            await using var connection = await _history.OpenForWriteAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction(deferred: false);
            await using (var create = Command(connection, transaction, CreateTable))
            {
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var rows = await ReadRowsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (rows.Count > 0)
            {
                // Another INU moved it in while this one waited for the lock.
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return FromRows(rows);
            }

            legacy = await ReadLegacyFileAsync(cancellationToken).ConfigureAwait(false);
            await WriteAsync(connection, transaction, [.. Rows(legacy.Settings), .. legacy.Others], cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (HistoryStore.IsStoreFailure(e))
        {
            // The database can't take them: use the file where it is, and try again next start.
            return await FromLegacyFileMeanwhileAsync(
                $"couldn't move settings from '{LegacyFilePath}' into '{DatabasePath}': {_history.Describe(e)}",
                cancellationToken).ConfigureAwait(false);
        }

        var deleted = TryDelete(LegacyFilePath);
        if (legacy.Error is { } error)
        {
            return new SettingsLoadResult(legacy.Settings, deleted ? $"{error} It has been deleted." : error) { Unread = SettingNames.All, Baseline = BaselineOf(legacy.Settings) };
        }

        return new SettingsLoadResult(legacy.Settings, null)
        {
            Baseline = BaselineOf(legacy.Settings),
            Notice = deleted
                ? $"Settings from '{LegacyFilePath}' are now kept in INU's database, '{DatabasePath}', and the file has been deleted."
                : $"Settings from '{LegacyFilePath}' are now kept in INU's database, '{DatabasePath}'. The file couldn't be deleted, and INU no longer reads it.",
        };
    }

    private sealed record LegacyRead(AppSettings Settings, IReadOnlyList<(string Name, string Json)> Others, string? Error);

    /// <summary>
    /// <c>settings.json</c> as decision 58 wrote it, with the settings this version knows and every
    /// other property's JSON, so a newer INU's settings move in too. A non-empty <c>proxy</c> becomes
    /// "always use" it (decision 100). Anything wrong gives the defaults and a message naming the file.
    /// </summary>
    private async Task<LegacyRead> ReadLegacyFileAsync(CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await FileSystem.ReadAllBytesAsync(LegacyFilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return new LegacyRead(AppSettings.Default, [], $"couldn't read settings from '{LegacyFilePath}': {e.Message} The defaults are in use.");
        }

        var damaged = new LegacyRead(AppSettings.Default, [], $"'{LegacyFilePath}' isn't a settings file INU can read, so the defaults are in use.");
        try
        {
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return damaged;
            }

            var settings = AppSettings.Default;
            var others = new List<(string, string)>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name == ProxyName)
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        return damaged;
                    }

                    var proxy = property.Value.GetString()!;
                    settings = settings with { Proxy = proxy, ProxyMode = string.IsNullOrWhiteSpace(proxy) ? ProxyMode.Environment : ProxyMode.Always };
                }
                else if (property.Name is KeepFullHistoryBodiesName or OpenCollectionsName)
                {
                    if (!TryApply(settings, property.Name, property.Value, out settings))
                    {
                        return damaged;
                    }
                }
                else
                {
                    others.Add((property.Name, property.Value.GetRawText()));
                }
            }

            return new LegacyRead(settings, others, null);
        }
        catch (JsonException)
        {
            return damaged;
        }
    }

    /// <summary>The settings in <paramref name="rows"/>; one that can't be read keeps its default and is named in the error.</summary>
    private SettingsLoadResult FromRows(Dictionary<string, string> rows)
    {
        var settings = AppSettings.Default;
        var unreadable = new List<string>();
        foreach (var (name, json) in rows)
        {
            if (name is not (KeepFullHistoryBodiesName or OpenCollectionsName or ProxyModeName or ProxyName or ThemeName or DensityName or ChosenEnvironmentsName or GlobalVariablesName or EnvironmentSecretsName or OAuth2ProfilesName))
            {
                // A newer INU's setting: kept, untouched.
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                if (!TryApply(settings, name, document.RootElement, out var applied))
                {
                    unreadable.Add(name);
                    continue;
                }

                settings = applied;
            }
            catch (JsonException)
            {
                unreadable.Add(name);
            }
        }

        // As this version writes what it read, so a row written another way but meaning the same
        // isn't rewritten by the next save; and as stored where it couldn't be read, so it is.
        var baseline = Rows(settings).ToDictionary(r => r.Name, r => r.Json, StringComparer.Ordinal);
        foreach (var name in unreadable)
        {
            baseline[name] = rows[name];
        }

        if (unreadable.Count == 0)
        {
            return new SettingsLoadResult(settings, null) { Baseline = new SettingsBaseline(baseline) };
        }

        unreadable.Sort(StringComparer.Ordinal);
        var names = string.Join(", ", unreadable);
        return new SettingsLoadResult(
            settings,
            $"INU's database, '{DatabasePath}', has {(unreadable.Count == 1 ? "a setting" : "settings")} it can't read ({names}), so {(unreadable.Count == 1 ? "that one is" : "those are")} at the default. Changing a setting will replace {(unreadable.Count == 1 ? "it" : "them")}.")
        {
            Unread = unreadable,
            Baseline = new SettingsBaseline(baseline),
        };
    }

    /// <summary>One known setting from its JSON. False when the value isn't that setting's type.</summary>
    private static bool TryApply(AppSettings settings, string name, JsonElement value, out AppSettings applied)
    {
        applied = settings;
        switch (name)
        {
            case KeepFullHistoryBodiesName when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                applied = settings with { KeepFullHistoryBodies = value.GetBoolean() };
                return true;
            case OpenCollectionsName when value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String):
                applied = settings with { OpenCollections = [.. value.EnumerateArray().Select(e => e.GetString()!)] };
                return true;
            case ProxyName when value.ValueKind == JsonValueKind.String:
                applied = settings with { Proxy = value.GetString()! };
                return true;
            case ProxyModeName when value.ValueKind == JsonValueKind.String && ParseMode(value.GetString()!) is { } mode:
                applied = settings with { ProxyMode = mode };
                return true;
            case ThemeName when value.ValueKind == JsonValueKind.String && ParseTheme(value.GetString()!) is { } theme:
                applied = settings with { Theme = theme };
                return true;
            case DensityName when value.ValueKind == JsonValueKind.String && ParseDensity(value.GetString()!) is { } density:
                applied = settings with { Density = density };
                return true;
            case ChosenEnvironmentsName when value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.String):
                applied = settings with
                {
                    ChosenEnvironments = value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal),
                };
                return true;
            case GlobalVariablesName when ParseGlobals(value) is { } globals:
                applied = settings with { Variables = settings.Variables with { Globals = globals } };
                return true;
            case EnvironmentSecretsName when ParseSecrets(value) is { } secrets:
                applied = settings with { Variables = settings.Variables with { Secrets = secrets } };
                return true;
            case OAuth2ProfilesName when ParseProfiles(value) is { } profiles:
                applied = settings with { OAuth2Profiles = profiles };
                return true;
            default:
                return false;
        }
    }

    /// <summary><c>[{"name", "value", "enabled", "secret"}]</c>, every field there and of its type; <c>null</c> otherwise.</summary>
    private static List<CollectionVariable>? ParseGlobals(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var globals = new List<CollectionVariable>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("value", out var text) || text.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !item.TryGetProperty("secret", out var secret) || secret.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return null;
            }

            globals.Add(new CollectionVariable(name.GetString()!, text.GetString()!, enabled.GetBoolean(), Secret: secret.GetBoolean()));
        }

        return globals;
    }

    /// <summary><c>[{"collection", "environment", "values": {name: value}}]</c>, every field there and of its type; <c>null</c> otherwise.</summary>
    private static List<EnvironmentSecrets>? ParseSecrets(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var secrets = new List<EnvironmentSecrets>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("collection", out var collection) || collection.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("environment", out var environment) || environment.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object
                || !values.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.String))
            {
                return null;
            }

            secrets.Add(new EnvironmentSecrets(
                collection.GetString()!,
                environment.GetString()!,
                values.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal)));
        }

        return secrets;
    }

    /// <summary>
    /// <c>[{"name", "tokenUrl", "clientId", "clientSecret", "scope", "credentialsPlacement"}]</c>, every
    /// field there and a string, the placement in Bruno's words (<c>body</c> or <c>basic_auth_header</c>);
    /// <c>null</c> otherwise.
    /// </summary>
    private static List<OAuth2Profile>? ParseProfiles(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

        var profiles = new List<OAuth2Profile>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || Text(item, "name") is not { } name
                || Text(item, "tokenUrl") is not { } tokenUrl
                || Text(item, "clientId") is not { } clientId
                || Text(item, "clientSecret") is not { } clientSecret
                || Text(item, "scope") is not { } scope
                || Text(item, "credentialsPlacement") is not { } placement
                || placement is not ("body" or "basic_auth_header"))
            {
                return null;
            }

            profiles.Add(new OAuth2Profile
            {
                Name = name,
                TokenUrl = tokenUrl,
                ClientId = clientId,
                ClientSecret = clientSecret,
                Scope = scope,
                CredentialsInHeader = placement == "basic_auth_header",
            });
        }

        return profiles;
    }

    private static ProxyMode? ParseMode(string value) => value switch
    {
        "environment" => ProxyMode.Environment,
        "always" => ProxyMode.Always,
        "never" => ProxyMode.Never,
        _ => null,
    };

    private static string ModeName(ProxyMode mode) => mode switch
    {
        ProxyMode.Always => "always",
        ProxyMode.Never => "never",
        _ => "environment",
    };

    private static ThemePreference? ParseTheme(string value) => value switch
    {
        "system" => ThemePreference.System,
        "light" => ThemePreference.Light,
        "dark" => ThemePreference.Dark,
        _ => null,
    };

    private static string ThemeValue(ThemePreference theme) => theme switch
    {
        ThemePreference.Light => "light",
        ThemePreference.Dark => "dark",
        _ => "system",
    };

    private static DensityPreference? ParseDensity(string value) => value switch
    {
        "compact" => DensityPreference.Compact,
        "comfortable" => DensityPreference.Comfortable,
        _ => null,
    };

    private static string DensityValue(DensityPreference density) => density == DensityPreference.Comfortable ? "comfortable" : "compact";

    /// <summary>Every setting this version knows, as a row of JSON text.</summary>
    private static List<(string Name, string Json)> Rows(AppSettings settings) =>
    [
        (KeepFullHistoryBodiesName, Json(w => w.WriteBooleanValue(settings.KeepFullHistoryBodies))),
        (OpenCollectionsName, Json(w =>
        {
            w.WriteStartArray();
            foreach (var path in settings.OpenCollections)
            {
                w.WriteStringValue(path);
            }

            w.WriteEndArray();
        })),
        (ProxyModeName, Json(w => w.WriteStringValue(ModeName(settings.ProxyMode)))),
        (ProxyName, Json(w => w.WriteStringValue(settings.Proxy))),
        (ThemeName, Json(w => w.WriteStringValue(ThemeValue(settings.Theme)))),
        (DensityName, Json(w => w.WriteStringValue(DensityValue(settings.Density)))),
        (ChosenEnvironmentsName, Json(w =>
        {
            w.WriteStartObject();
            foreach (var (collection, environment) in settings.ChosenEnvironments.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                w.WriteString(collection, environment);
            }

            w.WriteEndObject();
        })),
        (GlobalVariablesName, Json(w =>
        {
            w.WriteStartArray();
            foreach (var variable in settings.Variables.Globals)
            {
                w.WriteStartObject();
                w.WriteString("name", variable.Name);
                w.WriteString("value", variable.Value);
                w.WriteBoolean("enabled", variable.Enabled);
                w.WriteBoolean("secret", variable.Secret);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        })),
        (EnvironmentSecretsName, Json(w =>
        {
            w.WriteStartArray();
            foreach (var secrets in settings.Variables.Secrets)
            {
                w.WriteStartObject();
                w.WriteString("collection", secrets.Collection);
                w.WriteString("environment", secrets.Environment);
                w.WriteStartObject("values");
                foreach (var (name, value) in secrets.Values.OrderBy(v => v.Key, StringComparer.Ordinal))
                {
                    w.WriteString(name, value);
                }

                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        })),
        (OAuth2ProfilesName, Json(w =>
        {
            w.WriteStartArray();
            foreach (var profile in settings.OAuth2Profiles)
            {
                w.WriteStartObject();
                w.WriteString("name", profile.Name);
                w.WriteString("tokenUrl", profile.TokenUrl);
                w.WriteString("clientId", profile.ClientId);
                w.WriteString("clientSecret", profile.ClientSecret);
                w.WriteString("scope", profile.Scope);
                w.WriteString("credentialsPlacement", profile.CredentialsInHeader ? "basic_auth_header" : "body");
                w.WriteEndObject();
            }

            w.WriteEndArray();
        })),
    ];

    private static string Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            write(json);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task WriteAsync(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<(string Name, string Json)> rows, CancellationToken cancellationToken)
    {
        await using (var create = Command(connection, transaction, CreateTable))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var upsert = Command(connection, transaction, Upsert);
        var name = upsert.Parameters.Add("$name", SqliteType.Text);
        var value = upsert.Parameters.Add("$value", SqliteType.Text);
        foreach (var row in rows)
        {
            name.Value = row.Name;
            value.Value = row.Json;
            await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Every settings row, or none when the table doesn't exist yet (a database no settings have been saved in).</summary>
    private static async Task<Dictionary<string, string>> ReadRowsAsync(SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        var rows = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'settings'";
            if ((long)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! == 0)
            {
                return rows;
            }
        }

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT name, value FROM settings";
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows[reader.GetString(0)] = reader.GetString(1);
        }

        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private bool TryDelete(string path)
    {
        try
        {
            FileSystem.DeleteFile(path);
            return true;
        }
        catch (Exception e) when (FileFailure.IsExpected(e))
        {
            return false;
        }
    }
}
