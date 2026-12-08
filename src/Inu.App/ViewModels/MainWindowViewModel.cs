using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>
/// The window: request tabs, the history sidebar, and settings. It is also the tabs'
/// <see cref="ISendHost"/>, so every send goes through one engine and is saved with the current
/// settings, marked as sent from the GUI.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, ISendHost, IAsyncDisposable
{
    private readonly AppServices _services;

    public MainWindowViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        var store = services.History is { } options ? new HistoryStore(options) : null;
        History = new HistoryViewModel(store, services.Unavailable, services.Time, services.HistoryPollInterval);
        Settings = new SettingsViewModel(services.Settings);
        Tabs = [new RequestTabViewModel(this)];
        SelectedTab = Tabs[0];
    }

    public string Title { get; } = ProductInfo.Name;

    public HistoryViewModel History { get; }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<RequestTabViewModel> Tabs { get; }

    [ObservableProperty]
    public partial RequestTabViewModel? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(RequestTabViewModel? oldValue, RequestTabViewModel? newValue)
    {
        oldValue?.IsSelected = false;
        newValue?.IsSelected = true;
    }

    /// <summary>Why the last history entry couldn't be opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenError))]
    public partial string? OpenError { get; set; }

    public bool HasOpenError => OpenError is not null;

    public RequestEngine Engine => _services.Engine;

    public TimeProvider Time => _services.Time;

    public ISaveFilePicker? SaveFiles => _services.SaveFiles;

    /// <summary>Loads settings and starts watching history. Called once the window is open, so neither delays it.</summary>
    public async Task StartAsync()
    {
        if (_services.Spill is { } spill)
        {
            // Temporary body files a power cut left behind (decision 70), off the UI thread.
            _ = Task.Run(spill.RemoveLeftovers);
        }

        History.Start();
        await Settings.LoadAsync().ConfigureAwait(true);
    }

    public async Task<HistorySaveResult?> SaveAsync(HistoryRecord record)
    {
        if (_services.History is not { } options)
        {
            return null;
        }

        var store = new HistoryStore(options with { KeepFullBodies = Settings.KeepFullHistoryBodies });
        var saved = await store.SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
        History.PollNow();
        return saved;
    }

    [RelayCommand]
    private void NewTab()
    {
        var tab = new RequestTabViewModel(this);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    [RelayCommand]
    private void CloseTab(RequestTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null)
        {
            return;
        }

        if (tab.SendCancelCommand.CanExecute(null))
        {
            tab.SendCancelCommand.Execute(null);
        }

        tab.Release();
        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        if (Tabs.Count == 0)
        {
            Tabs.Add(new RequestTabViewModel(this));
        }

        SelectedTab = Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
    }

    /// <summary>Ctrl+Enter, or Cmd+Enter on macOS: sends the selected tab, or cancels it while it's sending.</summary>
    [RelayCommand]
    private void SendSelected()
    {
        if (SelectedTab is not { } tab)
        {
            return;
        }

        if (tab.IsSending)
        {
            tab.SendCancelCommand.Execute(null);
        }
        else
        {
            tab.SendCommand.Execute(null);
        }
    }

    /// <summary>
    /// Opens a history entry in a tab, ready to edit and send again. An entry already open and
    /// unchanged is selected instead of opened twice.
    /// </summary>
    [RelayCommand]
    private async Task OpenEntryAsync(HistoryItemViewModel? item)
    {
        if (item is null || _services.History is not { } options)
        {
            return;
        }

        var existing = Tabs.FirstOrDefault(t => t.HistoryId == item.Id && !t.IsSending);
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var store = new HistoryStore(options);
        var got = await Task.Run(() => store.GetAsync(item.Id, CancellationToken.None)).ConfigureAwait(true);
        if (!got.Succeeded || got.Entry is null)
        {
            OpenError = got.Error is { } error
                ? $"Couldn't open history entry {item.Id}: {error}"
                : $"History entry {item.Id} is no longer in history. It may have been pruned to keep history within its limits.";
            return;
        }

        OpenError = null;
        var (tab, response) = await RequestTabViewModel.FromHistoryAsync(this, got.Entry, Time.LocalTimeZone).ConfigureAwait(true);

        // Replace a tab nobody has typed into rather than piling up empty ones.
        if (SelectedTab is { } current && IsUntouched(current))
        {
            var index = Tabs.IndexOf(current);
            Tabs[index] = tab;
        }
        else
        {
            Tabs.Add(tab);
        }

        SelectedTab = tab;

        // The response a frame later, so building the tab's editor and the response's are two
        // layout passes of about 30 ms rather than one of 70 (decision 62).
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (tab.Response is null)
        {
            tab.Response = response;
        }
        else
        {
            // A send from the new tab got there first; this response, and the files it holds, go.
            response.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var tab in Tabs.Where(t => t.SendCancelCommand.CanExecute(null)))
        {
            tab.SendCancelCommand.Execute(null);
        }

        foreach (var tab in Tabs)
        {
            tab.Release();
        }

        await History.DisposeAsync().ConfigureAwait(false);
    }

    private static bool IsUntouched(RequestTabViewModel tab) =>
        tab.HistoryId is null && !tab.HasResponse && !tab.IsSending && string.IsNullOrEmpty(tab.Url) && tab.Body.TextLength == 0;
}
