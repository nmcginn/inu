using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Settings;

namespace Inu.App.ViewModels;

/// <summary>The settings flyout. A change is saved at once, off the UI thread; a failure is shown, never thrown.</summary>
public sealed partial class SettingsViewModel(SettingsStore? store) : ObservableObject
{
    private bool _loading;

    /// <summary>Keep history bodies over 8 MB whole (decision 55). Applies to the next send.</summary>
    [ObservableProperty]
    public partial bool KeepFullHistoryBodies { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool CanSave => store is not null;

    /// <summary>The collection folders open when INU last saved them (decision 84).</summary>
    public IReadOnlyList<string> OpenCollections { get; private set; } = [];

    /// <summary>The task of the latest save, for tests.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    public async Task LoadAsync()
    {
        if (store is null)
        {
            return;
        }

        var loaded = await Task.Run(() => store.LoadAsync(CancellationToken.None)).ConfigureAwait(true);
        _loading = true;
        try
        {
            KeepFullHistoryBodies = loaded.Settings.KeepFullHistoryBodies;
            OpenCollections = loaded.Settings.OpenCollections;
        }
        finally
        {
            _loading = false;
        }

        Error = loaded.Error is null ? null : $"Settings: {loaded.Error}";
    }

    partial void OnKeepFullHistoryBodiesChanged(bool value)
    {
        if (_loading || store is null)
        {
            return;
        }

        Saving = SaveAsync(Current());
    }

    /// <summary>Saves which collections are open, as they change.</summary>
    public void SaveOpenCollections(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.SequenceEqual(OpenCollections, StringComparer.Ordinal))
        {
            return;
        }

        OpenCollections = paths;
        if (store is not null)
        {
            Saving = SaveAsync(Current());
        }
    }

    private AppSettings Current() => new() { KeepFullHistoryBodies = KeepFullHistoryBodies, OpenCollections = OpenCollections };

    private async Task SaveAsync(AppSettings settings)
    {
        var previous = Saving;
        await previous.ConfigureAwait(true);
        var error = await Task.Run(() => store!.SaveAsync(settings, CancellationToken.None)).ConfigureAwait(true);
        Error = error is null ? null : $"Settings: {error}";
    }
}
