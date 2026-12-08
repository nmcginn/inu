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

    public SettingsStore? Settings { get; init; }

    /// <summary>Why there is no data directory, shown in place of the history list.</summary>
    public string? Unavailable { get; init; }

    /// <summary>Asks where to save a response body: the platform's dialog, or a test's answer.</summary>
    public ISaveFilePicker? SaveFiles { get; init; }

    /// <summary>How often the history list checks for changes (PLAN §4.4: about once a second).</summary>
    public TimeSpan HistoryPollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The real machine: the OS resolver, the system clock, and PLAN §4.4's data directory, which the CLI uses too.</summary>
    public static AppServices ForThisMachine()
    {
        var time = TimeProvider.System;
        var fileSystem = new PhysicalFileSystem();
        var spill = SpillSettings.ForTempDirectory(Path.GetTempPath(), fileSystem);
        var engine = new RequestEngine(new SystemHostResolver(), time, spill);
        var directory = HistoryLocation.DefaultDirectory(HistoryLocation.CurrentPlatform, Environment.GetEnvironmentVariable);
        if (directory is null)
        {
            var variable = HistoryLocation.CurrentPlatform == HostPlatform.Windows ? "LOCALAPPDATA" : "HOME";
            return new AppServices
            {
                Engine = engine,
                Spill = spill,
                Time = time,
                SaveFiles = new StorageSaveFilePicker(),
                Unavailable = $"INU can't tell where to keep history because {variable} isn't set. Requests still send; set {variable} and restart INU to keep them.",
            };
        }

        return new AppServices
        {
            Engine = engine,
            Spill = spill,
            Time = time,
            SaveFiles = new StorageSaveFilePicker(),
            History = new HistoryStoreOptions { Directory = directory, FileSystem = fileSystem },
            Settings = new SettingsStore(directory, fileSystem),
        };
    }
}
