using Inu.Core.GraphQL;
using Inu.Core.Handoff;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Settings;
using Inu.Core.Storage;

namespace Inu.App;

/// <summary>
/// Everything the window reaches outside itself, made in one place so tests can hand it a temporary
/// directory, a loopback resolver, and a short poll interval instead.
/// </summary>
public sealed record AppServices
{
    public required RequestEngine Engine { get; init; }

    /// <summary>Where the engine puts response bodies over 8 MB, so startup can clear what a power cut left (decision 70).</summary>
    public SpillSettings? Spill { get; init; }

    public required TimeProvider Time { get; init; }

    /// <summary>Where history lives, or <c>null</c> when INU couldn't work out a data directory.</summary>
    public HistoryStoreOptions? History { get; init; }

    /// <summary>INU's settings, in the history database (decision 100); <c>null</c> when there is no data directory.</summary>
    public SettingsStore? Settings { get; init; }

    /// <summary>
    /// A read of <see cref="Settings"/> already under way, which the window's settings use instead
    /// of reading again. <c>Program.Main</c> starts it before Avalonia does (decision 119), so by
    /// the time the window is made the theme is known, and its first frame is in that theme.
    /// </summary>
    public Task<SettingsLoadResult>? SettingsLoading { get; init; }

    /// <summary>
    /// The process's environment, for the proxy variables the CLI reads too (decision 63); tests
    /// hand in their own, so the machine's proxy never decides where a loopback request goes.
    /// </summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>
    /// Where fetched GraphQL schemas are kept between runs (decision 148); <c>null</c> keeps them
    /// in <see cref="History"/>'s database, or in memory alone without one. Tests hand in a store
    /// that counts what it's asked.
    /// </summary>
    public IGraphQLSchemaStore? GraphQLSchemas { get; init; }

    /// <summary>Why there is no data directory, shown in place of the history list.</summary>
    public string? Unavailable { get; init; }

    /// <summary>Asks where to save a response body: the platform's dialog, or a test's answer.</summary>
    public ISaveFilePicker? SaveFiles { get; init; }

    /// <summary>Asks which collection folder to open: the platform's dialog, or a test's answer.</summary>
    public IFolderPicker? Folders { get; init; }

    /// <summary>Asks which export to import (M13b): the platform's dialog, or a test's answer.</summary>
    public IOpenFilePicker? OpenFiles { get; init; }

    /// <summary>Opens a web link the user clicked in a schema's description (M32): the system browser, or a test's record.</summary>
    public IWebBrowser? WebBrowser { get; init; }

    /// <summary>How collections are read from disk (decision 50); tests may hand in a disk that fails.</summary>
    public IFileSystem CollectionFiles { get; init; } = new PhysicalFileSystem();

    /// <summary>
    /// Where the window listens for <c>inu open</c> (decision 81): the user's own endpoint, the same
    /// one the CLI works out; a fresh one in tests; <c>null</c> to not listen at all.
    /// </summary>
    public string? OpenEndpoint { get; init; }

    /// <summary>How often a window that isn't the one <c>inu open</c> reaches checks whether it can be, once the other INU has closed.</summary>
    public TimeSpan HandoffRetryInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often open collections are checked for changes made outside INU while the window is
    /// visible (decision 96); the window coming to the front checks at once.
    /// </summary>
    public TimeSpan CollectionPollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often the history list checks for changes (PLAN §4.4: about once a second).</summary>
    public TimeSpan HistoryPollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>These services, with the settings being read on the thread pool from now on.</summary>
    public AppServices StartLoadingSettings() =>
        Settings is { } settings ? this with { SettingsLoading = Task.Run(() => settings.LoadAsync(CancellationToken.None)) } : this;

    /// <summary>The real machine: the OS resolver, the system clock, and PLAN §4.4's data directory, which the CLI uses too.</summary>
    public static AppServices ForThisMachine()
    {
        var time = TimeProvider.System;
        var fileSystem = new PhysicalFileSystem();
        var spill = SpillSettings.ForTempDirectory(Path.GetTempPath(), fileSystem);
        var engine = new RequestEngine(new SystemHostResolver(), time, spill);
        var directory = HistoryLocation.DefaultDirectory(HistoryLocation.CurrentPlatform, System.Environment.GetEnvironmentVariable);
        var openEndpoint = Core.Handoff.OpenEndpoint.For(HistoryLocation.CurrentPlatform, System.Environment.UserName, directory);
        if (directory is null)
        {
            var variable = HistoryLocation.CurrentPlatform == HostPlatform.Windows ? "LOCALAPPDATA" : "HOME";
            return new AppServices
            {
                Engine = engine,
                Spill = spill,
                Time = time,
                SaveFiles = new StorageSaveFilePicker(),
                Folders = new StorageFolderPicker(),
                OpenFiles = new StorageOpenFilePicker(),
                WebBrowser = new SystemWebBrowser(),
                OpenEndpoint = openEndpoint,
                Unavailable = $"INU can't tell where to keep history because {variable} isn't set. Requests still send; set {variable} and restart INU to keep them.",
            };
        }

        var history = new HistoryStoreOptions { Directory = directory, FileSystem = fileSystem };
        return new AppServices
        {
            Engine = engine,
            Spill = spill,
            Time = time,
            SaveFiles = new StorageSaveFilePicker(),
            Folders = new StorageFolderPicker(),
            OpenFiles = new StorageOpenFilePicker(),
            WebBrowser = new SystemWebBrowser(),
            OpenEndpoint = openEndpoint,
            History = history,
            Settings = new SettingsStore(history),
        };
    }
}
