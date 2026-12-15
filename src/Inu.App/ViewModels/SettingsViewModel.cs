using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Http;
using Inu.Core.Settings;

namespace Inu.App.ViewModels;

/// <summary>
/// The settings flyout. A change is saved at once, off the UI thread, to the history database
/// (decision 100); a failure is shown, never thrown, and the change applies until INU quits.
/// </summary>
public sealed partial class SettingsViewModel(SettingsStore? store, Task<SettingsLoadResult>? loading = null) : ObservableObject
{
    private bool _loading;
    private Task? _load;

    /// <summary>How messages, <c>-v</c>-style traces, and history name the proxy setting, where curl's would name <c>-x</c>.</summary>
    public const string ProxySettingName = "INU's proxy setting";

    /// <summary>Counts saves, so only the latest of several queued behind a slow one writes.</summary>
    private int _saves;

    /// <summary>
    /// The settings as this window last read or wrote them: a save writes only what differs, so
    /// another INU's window saving meanwhile keeps its changes (decision 151).
    /// </summary>
    private SettingsBaseline _stored = SettingsBaseline.None;

    /// <summary>
    /// How the proxy is chosen (decision 100): the variables (the default), <see cref="Proxy"/> for
    /// every URL, or none. Applies to the next send.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesEnvironmentProxy), nameof(AlwaysUsesProxy), nameof(NeverUsesProxy), nameof(ProxyError), nameof(HasProxyError))]
    public partial ProxyMode ProxyMode { get; set; }

    /// <summary>The "use the environment" choice, for its radio button.</summary>
    public bool UsesEnvironmentProxy
    {
        get => ProxyMode == ProxyMode.Environment;
        set => Choose(ProxyMode.Environment, value);
    }

    /// <summary>The "always use this proxy" choice, which also enables the address.</summary>
    public bool AlwaysUsesProxy
    {
        get => ProxyMode == ProxyMode.Always;
        set => Choose(ProxyMode.Always, value);
    }

    /// <summary>The "never use a proxy" choice.</summary>
    public bool NeverUsesProxy
    {
        get => ProxyMode == ProxyMode.Never;
        set => Choose(ProxyMode.Never, value);
    }

    /// <summary>
    /// The proxy's address for "always use", as typed; kept under the other modes so switching back
    /// doesn't lose it. Saved as it is typed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProxyError), nameof(HasProxyError))]
    public partial string Proxy { get; set; } = "";

    /// <summary>
    /// Why the address can't be used, as a send through it would say, when the mode uses it;
    /// <c>null</c> when it can, or the mode doesn't use it.
    /// </summary>
    public string? ProxyError =>
        ProxyMode == ProxyMode.Always && !ProxyServer.TryParse(Proxy.Trim(), ProxySettingName, null, out _, out var error) ? error : null;

    public bool HasProxyError => ProxyError is not null;

    /// <summary>
    /// Whether the window follows the operating system's light or dark look (the default), or
    /// always uses one. Applies at once.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FollowsSystemTheme), nameof(UsesLightTheme), nameof(UsesDarkTheme))]
    public partial ThemePreference Theme { get; set; }

    /// <summary>The "match the system" choice, for its radio button.</summary>
    public bool FollowsSystemTheme
    {
        get => Theme == ThemePreference.System;
        set => Choose(ThemePreference.System, value);
    }

    /// <summary>The "light" choice.</summary>
    public bool UsesLightTheme
    {
        get => Theme == ThemePreference.Light;
        set => Choose(ThemePreference.Light, value);
    }

    /// <summary>The "dark" choice.</summary>
    public bool UsesDarkTheme
    {
        get => Theme == ThemePreference.Dark;
        set => Choose(ThemePreference.Dark, value);
    }

    /// <summary>
    /// How much room the window gives its controls (decision 150): Compact, the default, or
    /// Comfortable. Applies at once, to every tab and panel.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompact), nameof(IsComfortable))]
    public partial DensityPreference Density { get; set; }

    /// <summary>The "compact" choice, for its radio button.</summary>
    public bool IsCompact
    {
        get => Density == DensityPreference.Compact;
        set => Choose(DensityPreference.Compact, value);
    }

    /// <summary>The "comfortable" choice.</summary>
    public bool IsComfortable
    {
        get => Density == DensityPreference.Comfortable;
        set => Choose(DensityPreference.Comfortable, value);
    }

    /// <summary>Keep history bodies over 8 MB whole (decision 55). Applies to the next send.</summary>
    [ObservableProperty]
    public partial bool KeepFullHistoryBodies { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>What happened to an earlier INU's <c>settings.json</c>, said once, by the start that moved it in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    public bool HasNotice => Notice is not null;

    public bool CanSave => store is not null;

    /// <summary>The collection folders open when INU last saved them (decision 84).</summary>
    public IReadOnlyList<string> OpenCollections { get; private set; } = [];

    /// <summary>The environment chosen for each collection, by its folder (decision 127).</summary>
    public IReadOnlyDictionary<string, string> ChosenEnvironments { get; private set; } = new Dictionary<string, string>();

    /// <summary>INU's global variables and secrets' values (decisions 126, 127); read at each send.</summary>
    public StoredVariables Variables { get; private set; } = StoredVariables.None;

    /// <summary>The OAuth 2.0 profiles <c>inu send --oauth2-profile</c> reads (decision 132).</summary>
    public IReadOnlyList<OAuth2Profile> OAuth2Profiles { get; private set; } = [];

    /// <summary>The environment chosen for the collection at <paramref name="directory"/>, or <c>null</c> for none.</summary>
    public string? EnvironmentFor(string directory) => ChosenEnvironments.TryGetValue(directory, out var name) ? name : null;

    /// <summary>The task of the latest save, for tests.</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>The proxy a send uses now, from this setting and <paramref name="environment"/> (decision 100).</summary>
    public ProxySettings? ResolveProxy(Func<string, string?> environment) =>
        ProxyEnvironment.ForSetting(ProxyMode, Proxy, ProxySettingName, environment);

    /// <summary>
    /// Reads the settings, once: a second call gets the first's load. A read already under way
    /// (<see cref="AppServices.SettingsLoading"/>) is used instead of a new one; when it has
    /// finished, the settings apply before this returns, so the window is in its theme from its
    /// first frame (decision 119).
    /// </summary>
    public Task LoadAsync() => _load ??= LoadOnceAsync();

    private async Task LoadOnceAsync()
    {
        if (store is null)
        {
            return;
        }

        var loaded = await (loading ?? Task.Run(() => store.LoadAsync(CancellationToken.None))).ConfigureAwait(true);
        _loading = true;
        try
        {
            KeepFullHistoryBodies = loaded.Settings.KeepFullHistoryBodies;
            OpenCollections = loaded.Settings.OpenCollections;
            Proxy = loaded.Settings.Proxy;
            ProxyMode = loaded.Settings.ProxyMode;
            Theme = loaded.Settings.Theme;
            Density = loaded.Settings.Density;
            ChosenEnvironments = loaded.Settings.ChosenEnvironments;
            Variables = loaded.Settings.Variables;
            OAuth2Profiles = loaded.Settings.OAuth2Profiles;
            _stored = loaded.Baseline;
        }
        finally
        {
            _loading = false;
        }

        Error = loaded.Error is null ? null : $"Settings: {loaded.Error}";
        Notice = loaded.Notice;
    }

    private void Choose(ProxyMode mode, bool chosen)
    {
        // A radio button reports being cleared as well as chosen; only the choice matters.
        if (chosen)
        {
            ProxyMode = mode;
        }
    }

    private void Choose(ThemePreference theme, bool chosen)
    {
        if (chosen)
        {
            Theme = theme;
        }
    }

    private void Choose(DensityPreference density, bool chosen)
    {
        if (chosen)
        {
            Density = density;
        }
    }

    partial void OnKeepFullHistoryBodiesChanged(bool value) => SaveChange();

    partial void OnProxyChanged(string value) => SaveChange();

    partial void OnProxyModeChanged(ProxyMode value) => SaveChange();

    partial void OnThemeChanged(ThemePreference value) => SaveChange();

    partial void OnDensityChanged(DensityPreference value) => SaveChange();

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

    /// <summary>Chooses <paramref name="environment"/> for the collection at <paramref name="directory"/> (<c>null</c> for none), and saves it.</summary>
    public void ChooseEnvironment(string directory, string? environment)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (EnvironmentFor(directory) == environment)
        {
            return;
        }

        var chosen = new Dictionary<string, string>(ChosenEnvironments, StringComparer.Ordinal);
        if (environment is null)
        {
            chosen.Remove(directory);
        }
        else
        {
            chosen[directory] = environment;
        }

        ChosenEnvironments = chosen;
        SaveChange();
    }

    /// <summary>Takes the global variables and secrets' values the Variables panel saved, and saves them.</summary>
    public void SaveVariables(StoredVariables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (variables.Equals(Variables))
        {
            return;
        }

        Variables = variables;
        SaveChange();
    }

    /// <summary>Takes the profiles the OAuth 2.0 profiles panel saved, and saves them.</summary>
    public void SaveOAuth2Profiles(IReadOnlyList<OAuth2Profile> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        if (profiles.SequenceEqual(OAuth2Profiles))
        {
            return;
        }

        OAuth2Profiles = profiles;
        SaveChange();
    }

    private void SaveChange()
    {
        if (_loading || store is null)
        {
            return;
        }

        Saving = SaveAsync(Current());
    }

    private AppSettings Current() => new()
    {
        KeepFullHistoryBodies = KeepFullHistoryBodies,
        OpenCollections = OpenCollections,
        ProxyMode = ProxyMode,
        Proxy = Proxy,
        Theme = Theme,
        Density = Density,
        ChosenEnvironments = ChosenEnvironments,
        Variables = Variables,
        OAuth2Profiles = OAuth2Profiles,
    };

    private async Task SaveAsync(AppSettings settings)
    {
        var save = ++_saves;
        var previous = Saving;
        await previous.ConfigureAwait(true);
        if (save != _saves)
        {
            // A later change is queued behind this one and saves everything this would have:
            // typing a proxy address writes once or twice, not once a key.
            return;
        }

        var since = _stored;
        var saved = await Task.Run(() => store!.SaveAsync(settings, since, CancellationToken.None)).ConfigureAwait(true);
        _stored = saved.Baseline;
        Error = saved.Error is null ? null : $"Settings: {saved.Error} The change applies until INU quits.";
    }
}
