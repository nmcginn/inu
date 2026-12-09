using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Http;
using Inu.Core.Settings;

namespace Inu.App.ViewModels;

/// <summary>The settings flyout. A change is saved at once, off the UI thread; a failure is shown, never thrown.</summary>
public sealed partial class SettingsViewModel(SettingsStore? store) : ObservableObject
{
    private bool _loading;

    /// <summary>How messages, <c>-v</c>-style traces, and history name the proxy setting, where curl's would name <c>-x</c>.</summary>
    public const string ProxySettingName = "INU's proxy setting";

    /// <summary>Counts saves, so only the latest of several queued behind a slow one writes the file.</summary>
    private int _saves;

    /// <summary>
    /// The proxy for every URL, overriding the proxy variables (decision 63). Empty uses the
    /// environment. Applies to the next send; saved as it is typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProxyError), nameof(HasProxyError))]
    public partial string Proxy { get; set; } = "";

    /// <summary>Why the proxy typed can't be used, as a send through it would say; <c>null</c> when it can, or is empty.</summary>
    public string? ProxyError =>
        ProxyOverride is { } address && !ProxyServer.TryParse(address, ProxySettingName, null, out _, out var error) ? error : null;

    public bool HasProxyError => ProxyError is not null;

    /// <summary>The proxy setting as an override of the environment, or <c>null</c> when it is blank.</summary>
    public string? ProxyOverride => string.IsNullOrWhiteSpace(Proxy) ? null : Proxy.Trim();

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
            Proxy = loaded.Settings.Proxy;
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

    partial void OnProxyChanged(string value)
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

    private AppSettings Current() => new() { KeepFullHistoryBodies = KeepFullHistoryBodies, OpenCollections = OpenCollections, Proxy = Proxy };

    private async Task SaveAsync(AppSettings settings)
    {
        var save = ++_saves;
        var previous = Saving;
        await previous.ConfigureAwait(true);
        if (save != _saves)
        {
            // A later change is queued behind this one and saves everything this would have:
            // typing a proxy address writes the file once or twice, not once a key.
            return;
        }

        var error = await Task.Run(() => store!.SaveAsync(settings, CancellationToken.None)).ConfigureAwait(true);
        Error = error is null ? null : $"Settings: {error}";
    }
}
