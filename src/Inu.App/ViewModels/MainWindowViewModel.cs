using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core;
using Inu.Core.Auth;
using Inu.Core.Collections;
using Inu.Core.Curl;
using Inu.Core.GraphQL;
using Inu.Core.Handoff;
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
    private readonly CancellationTokenSource _stopListening = new();
    private Task? _listening;
    private OpenListener? _listener;

    public MainWindowViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        var store = services.History is { } options ? new HistoryStore(options) : null;
        History = new HistoryViewModel(store, services.Unavailable, services.Time, services.HistoryPollInterval);
        Settings = new SettingsViewModel(services.Settings, services.SettingsLoading);
        Collections = new CollectionsViewModel(services.Folders, services.CollectionFiles, Settings.SaveOpenCollections, OnCollectionChangedOutsideAsync);
        Collections.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CollectionsViewModel.SelectedRow))
            {
                NewRequestCommand.NotifyCanExecuteChanged();
                RenameRequestCommand.NotifyCanExecuteChanged();
                MoveRequestCommand.NotifyCanExecuteChanged();
            }
        };
        Tabs = [new RequestTabViewModel(this)];
        SelectedTab = Tabs[0];
    }

    public string Title { get; } = ProductInfo.Name;

    public HistoryViewModel History { get; }

    public SettingsViewModel Settings { get; }

    public CollectionsViewModel Collections { get; }

    /// <summary>Reopening last session's collections, started once settings are loaded; for tests.</summary>
    internal Task RestoringCollections { get; private set; } = Task.CompletedTask;

    public ObservableCollection<RequestTabViewModel> Tabs { get; }

    [ObservableProperty]
    public partial RequestTabViewModel? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(RequestTabViewModel? oldValue, RequestTabViewModel? newValue)
    {
        oldValue?.IsSelected = false;
        newValue?.IsSelected = true;
    }

    /// <summary>Why the last history entry or collection request couldn't be opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenError))]
    public partial string? OpenError { get; set; }

    public bool HasOpenError => OpenError is not null;

    /// <summary>
    /// Whether this window takes <c>inu open</c>'s ids: <c>null</c> until it knows, then listening,
    /// or not because another INU of this user's already does (decision 81).
    /// </summary>
    [ObservableProperty]
    public partial OpenListenStatus? Handoff { get; private set; }

    /// <summary>"Save to collection", while it's open over the window (decision 94).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSaveToCollectionOpen), nameof(IsPanelOpen))]
    public partial SaveToCollectionViewModel? SaveToCollection { get; private set; }

    public bool IsSaveToCollectionOpen => SaveToCollection is not null;

    /// <summary>New request, Rename, or Move, while it's open over the window (decision 95).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRequestFileOpen), nameof(IsPanelOpen))]
    public partial RequestFileViewModel? RequestFile { get; private set; }

    public bool IsRequestFileOpen => RequestFile is not null;

    /// <summary>The Variables panel, while it's open over the window (decision 127).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVariablesOpen), nameof(IsPanelOpen))]
    public partial VariablesViewModel? Variables { get; private set; }

    public bool IsVariablesOpen => Variables is not null;

    /// <summary>The OAuth 2.0 profiles panel, while it's open over the window (decision 132).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOAuth2ProfilesOpen), nameof(IsPanelOpen))]
    public partial OAuth2ProfilesViewModel? OAuth2Profiles { get; private set; }

    public bool IsOAuth2ProfilesOpen => OAuth2Profiles is not null;

    /// <summary>"Paste a curl command", while it's open over the window (decision 138).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPasteCurlOpen), nameof(IsPanelOpen))]
    public partial PasteCurlViewModel? PasteCurl { get; private set; }

    public bool IsPasteCurlOpen => PasteCurl is not null;

    /// <summary>"Import collection", while it's open over the window (M13b, decision 153).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImportCollectionOpen), nameof(IsPanelOpen))]
    public partial ImportCollectionViewModel? ImportCollection { get; private set; }

    public bool IsImportCollectionOpen => ImportCollection is not null;

    /// <summary>The folder the last import went into, where the next one starts.</summary>
    private string? _importLocation;

    /// <summary>"Save your edits?", while closing a tab or quitting asks it over the window (decision 124).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnsavedEditsOpen), nameof(IsPanelOpen))]
    public partial UnsavedEditsViewModel? UnsavedEdits { get; private set; }

    public bool IsUnsavedEditsOpen => UnsavedEdits is not null;

    /// <summary>A panel over the window has the keyboard, so the window's shortcuts are off.</summary>
    public bool IsPanelOpen =>
        SaveToCollection is not null || RequestFile is not null || Variables is not null || OAuth2Profiles is not null || PasteCurl is not null || ImportCollection is not null || UnsavedEdits is not null;

    /// <summary>
    /// The person chose to quit, after saving or not saving whatever needed asking about: the window
    /// closes, and INU shuts down, without asking again.
    /// </summary>
    public bool QuitConfirmed { get; private set; }

    /// <summary>Set while quitting is being asked about, so a second Cmd+Q or click on the window's close button doesn't ask twice.</summary>
    private bool _askingToQuit;

    /// <summary>Tabs whose closing is being asked about, so a second Ctrl+W or click doesn't ask twice.</summary>
    private readonly HashSet<RequestTabViewModel> _closing = [];

    /// <summary>Raised when <c>inu open</c> hands this window an id: the window comes to the front.</summary>
    public event EventHandler? ActivationRequested;

    public RequestEngine Engine => _services.Engine;

    /// <summary>Read at each send: a handful of variable lookups, and the setting takes effect at once.</summary>
    public ProxySettings? Proxy => Settings.ResolveProxy(_services.Environment);

    public TimeProvider Time => _services.Time;

    public ISaveFilePicker? SaveFiles => _services.SaveFiles;

    public IWebBrowser? WebBrowser => _services.WebBrowser;

    public Core.Storage.IFileSystem CollectionFiles => _services.CollectionFiles;

    /// <summary>In the history database, beside the settings (decision 133); none kept without a data directory.</summary>
    public IOAuth2TokenCache TokenCache => _tokenCache ??= _services.History is { } history ? new OAuth2TokenStore(history, _services.Time) : OAuth2TokenCaches.None;

    private IOAuth2TokenCache? _tokenCache;

    /// <summary>
    /// Fetched schemas, kept in the history database beside the tokens (decision 148) and read
    /// from it only when a tab asks for one; in memory alone without a data directory.
    /// </summary>
    public GraphQLSchemaCache Schemas => _schemas ??= new GraphQLSchemaCache(_services.GraphQLSchemas ?? (_services.History is { } history ? new GraphQLSchemaStore(history) : null));

    private GraphQLSchemaCache? _schemas;

    public Task<PrepareResult> PrepareAsync(CollectionTree collection, CollectionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(request);
        var files = _services.CollectionFiles;
        var chosen = Settings.EnvironmentFor(collection.Directory);
        var sources = new VariableSources { Stored = Settings.Variables, ProcessEnvironment = _services.Environment };
        return Task.Run(
            async () =>
            {
                string? problem = null;
                if (chosen is not null)
                {
                    var (loaded, error) = await CollectionEnvironments.LoadAsync(collection, chosen, files, cancellationToken).ConfigureAwait(false);
                    if (loaded is null)
                    {
                        problem = $"The environment '{chosen}' chosen for {collection.Name} can't be used, so the request is filled in without one. {error}";
                    }
                    else
                    {
                        sources = sources with { Environment = loaded };
                    }
                }

                var result = await CollectionRequestPreparer.PrepareAsync(collection, request, files, sources, cancellationToken).ConfigureAwait(false);
                return problem is not null && result.Request is { } prepared
                    ? result with { Request = prepared with { Notes = [problem, .. prepared.Notes] } }
                    : result;
            },
            CancellationToken.None);
    }

    public async Task<(IReadOnlyList<string> Names, string? Chosen)> EnvironmentsAsync(CollectionTree collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        var files = _services.CollectionFiles;
        var names = await Task.Run(() => CollectionEnvironments.Names(collection, files)).ConfigureAwait(true);
        return (names, Settings.EnvironmentFor(collection.Directory));
    }

    /// <summary>
    /// A collection tab chose an environment: it's kept with the settings, and every tab of the
    /// collection shows it and says what its request is filled in with now.
    /// </summary>
    public void ChooseEnvironment(RequestTabViewModel tab, string? environment)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.Collection is not { } collection)
        {
            return;
        }

        Settings.ChooseEnvironment(collection.Directory, environment);
        foreach (var other in Tabs.Where(t => t.Collection is { } c && string.Equals(c.Directory, collection.Directory, StringComparison.Ordinal)).ToList())
        {
            if (other != tab)
            {
                UiWork.Start(other.RefreshEnvironmentsAsync);
            }

            UiWork.Start(other.RefreshNotesAsync);
        }
    }

    /// <summary>
    /// "Variables": INU's global variables, and, from a collection tab (or with one selected), the
    /// secrets of the environment chosen for its collection, over the window.
    /// </summary>
    [RelayCommand]
    public void OpenVariables(RequestTabViewModel? tab)
    {
        if (IsPanelOpen)
        {
            return;
        }

        tab ??= SelectedTab;
        var collection = tab?.Collection;
        var environment = collection is null ? null : Settings.EnvironmentFor(collection.Directory);
        var panel = new VariablesViewModel(
            Settings.Variables,
            collection,
            environment,
            _services.CollectionFiles,
            saved =>
            {
                Settings.SaveVariables(saved);
                foreach (var open in Tabs.Where(t => t.IsCollectionRequest).ToList())
                {
                    UiWork.Start(open.RefreshNotesAsync);
                }
            },
            closed => Variables = Variables == closed ? null : Variables);
        Variables = panel;
        UiWork.Start(panel.LoadAsync);
    }

    /// <summary>"OAuth 2.0 profiles…" under Settings: the profiles <c>inu send --oauth2-profile</c> uses, over the window.</summary>
    [RelayCommand]
    public void OpenOAuth2Profiles()
    {
        if (IsPanelOpen)
        {
            return;
        }

        OAuth2Profiles = new OAuth2ProfilesViewModel(
            Settings.OAuth2Profiles,
            Settings.SaveOAuth2Profiles,
            closed => OAuth2Profiles = OAuth2Profiles == closed ? null : OAuth2Profiles);
    }

    /// <summary>
    /// Loads settings, starts watching history, and starts listening for <c>inu open</c>. Called
    /// once the window is open, so none of it delays the window.
    /// </summary>
    /// <param name="openId">The entry INU was started on (<c>INU --open &lt;id&gt;</c>), opened once the rest is going.</param>
    public async Task StartAsync(string? openId = null)
    {
        if (_services.Spill is { } spill)
        {
            // Temporary body files a power cut left behind (decision 70), off the UI thread.
            _ = Task.Run(spill.RemoveLeftovers);
        }

        History.Start();
        if (_services.OpenEndpoint is { } endpoint && _listening is null)
        {
            var fileSystem = _services.History?.FileSystem ?? new Core.Storage.PhysicalFileSystem();
            _listening = Task.Run(() => ListenAsync(endpoint, fileSystem, _stopListening.Token));
        }

        Collections.StartWatching(_services.CollectionPollInterval);
        await Settings.LoadAsync().ConfigureAwait(true);
        if (Settings.OpenCollections.Count > 0)
        {
            // In the background: an entry INU was started to open shouldn't wait for a large collection.
            RestoringCollections = Collections.RestoreAsync(Settings.OpenCollections);
        }

        if (openId is not null)
        {
            await OpenHistoryIdAsync(openId).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Off the UI thread: becomes the window <c>inu open</c> hands ids to, or, while another INU
    /// is, checks again every <see cref="AppServices.HandoffRetryInterval"/> and takes over once it
    /// closes. Otherwise <c>inu open</c> would find nothing listening and, on macOS, bring this
    /// INU forward without the id (decision 81).
    /// </summary>
    private async Task ListenAsync(string endpoint, Core.Storage.IFileSystem fileSystem, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var result = await OpenListener.StartAsync(endpoint, fileSystem, OnHandedOff, cancellationToken).ConfigureAwait(false);
                _listener = result.Listener;
                Dispatcher.UIThread.Post(() => Handoff = result.Status);
                if (result.Status != OpenListenStatus.AlreadyListening)
                {
                    // Listening, or failed in a way that waiting won't mend (the data directory can't be made).
                    return;
                }

                await Task.Delay(_services.HandoffRetryInterval, _services.Time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing.
        }
    }

    /// <summary>On the listener's thread: an id from <c>inu open</c>, opened on the UI thread.</summary>
    private void OnHandedOff(string id) =>
        Dispatcher.UIThread.Post(() => UiWork.Start(() =>
        {
            ActivationRequested?.Invoke(this, EventArgs.Empty);
            return OpenHistoryIdAsync(id);
        }));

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

    /// <summary>
    /// The sidebar's "Save to collection…": the entry chosen (or the one selected), into a folder of
    /// an open collection.
    /// </summary>
    [RelayCommand]
    private void SaveEntryToCollection(HistoryItemViewModel? item)
    {
        item ??= History.SelectedItem;
        if (item is not null)
        {
            OpenSaveToCollection(item.Id, editor: null, fromTab: false);
        }
    }

    /// <summary>A tab's "Save to collection…", and Ctrl+S: its last send, which the panel compares with the editor now.</summary>
    public Task SaveToCollectionAsync(RequestTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.CanSaveToCollection && tab.EntryId is { } id)
        {
            (RequestSpec, SendOptions)? editor = tab.TryBuild(out var request, out var options, out _) ? (request, options) : null;
            OpenSaveToCollection(id, editor, fromTab: true, tab.SentGraphQL());
        }

        return Task.CompletedTask;
    }

    private void OpenSaveToCollection(string id, (RequestSpec Request, SendOptions Options)? editor, bool fromTab, GraphQLBodyParts? graphQL = null)
    {
        if (_services.History is not { } options || IsPanelOpen)
        {
            return;
        }

        // Offer the folder chosen in the collections sidebar: after a save, the one just saved into.
        var startIn = Collections.SelectedRow switch
        {
            { Kind: CollectionRowKind.Request or CollectionRowKind.Broken } row => row.Item.Parent?.Path,
            { } row => row.Item.Path,
            null => null,
        };
        SaveToCollection = new SaveToCollectionViewModel(
            id, new HistoryStore(options), _services.CollectionFiles, Collections, Time.LocalTimeZone, editor, fromTab, startIn, closed => SaveToCollection = SaveToCollection == closed ? null : SaveToCollection, graphQL);
    }

    /// <summary>
    /// The collections sidebar's "New request…": a request in the folder chosen (or the selected
    /// row's), or in the folder of the request chosen.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanNewRequest))]
    private void NewRequest(CollectionRowViewModel? row)
    {
        row ??= Collections.SelectedRow;
        var folder = row switch
        {
            null => null,
            { Kind: CollectionRowKind.Request or CollectionRowKind.Broken } => row.Item.Parent,
            _ => row.Folder,
        };
        if (row is not null && folder is not null)
        {
            OpenRequestFile(RequestFileAction.Create, row.Collection, folder);
        }
    }

    private bool CanNewRequest(CollectionRowViewModel? row) => (row ?? Collections.SelectedRow) is not null;

    private bool IsRequest(CollectionRowViewModel? row) => (row ?? Collections.SelectedRow) is { Item: CollectionRequest };

    /// <summary>"Rename…", or F2 in the collections list: the request chosen, or the one selected.</summary>
    [RelayCommand(CanExecute = nameof(IsRequest))]
    private void RenameRequest(CollectionRowViewModel? row)
    {
        row ??= Collections.SelectedRow;
        if (row is { Item: CollectionRequest request })
        {
            OpenRequestFile(RequestFileAction.Rename, row.Collection, request);
        }
    }

    /// <summary>"Move to…": the request chosen, or the one selected, into another folder of its collection.</summary>
    [RelayCommand(CanExecute = nameof(IsRequest))]
    private void MoveRequest(CollectionRowViewModel? row)
    {
        row ??= Collections.SelectedRow;
        if (row is { Item: CollectionRequest request })
        {
            OpenRequestFile(RequestFileAction.Move, row.Collection, request);
        }
    }

    private void OpenRequestFile(RequestFileAction action, CollectionTree collection, CollectionItem item)
    {
        if (IsPanelOpen)
        {
            return;
        }

        RequestFile = new RequestFileViewModel(
            action, collection, item, Collections, _services.CollectionFiles, OnRequestFileChangedAsync, closed => RequestFile = RequestFile == closed ? null : RequestFile);
    }

    /// <summary>
    /// A request file was created, renamed, or moved: a new one opens in a tab, ready to fill in,
    /// and the tabs of a renamed or moved one follow it, keeping their edits. What a moved request's
    /// new folder gives it shows above its own headers at once (decision 105).
    /// </summary>
    private async Task OnRequestFileChangedAsync(RequestFileChange change)
    {
        var request = change.Request;
        if (change.OldPath is null)
        {
            await OpenCollectionRequestAsync(change.Collection, request).ConfigureAwait(true);

            // A new GraphQL request opens in its query editor, as Bruno opens one on its query (M12b).
            if (request.Kind == CollectionRequestKind.GraphQL && SelectedTab is { } tab && tab.CollectionPath == request.Path)
            {
                tab.StartsInQuery = true;
            }

            return;
        }

        var prepared = await PrepareAsync(change.Collection, request, CancellationToken.None).ConfigureAwait(true);
        if (prepared.Request is not { } now)
        {
            return;
        }

        foreach (var tab in Tabs.Where(t => t.CollectionPath == change.OldPath).ToList())
        {
            tab.TakeFile(change.Collection, request, now);
        }
    }

    /// <summary>
    /// Ctrl+S on a collection tab (decision 105): its edits into its request's file, changing only
    /// what differs, while the check for changes made outside INU waits (decision 96). The
    /// collection is read again either way, and a tab whose file changed meanwhile says so and
    /// offers to reload, as for any change made outside INU.
    /// </summary>
    public async Task<string?> SaveRequestFileAsync(RequestTabViewModel tab, CollectionRequestContent content)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(content);
        if (tab.FileRequest is not { } request || tab.Collection is not { } old)
        {
            return null;
        }

        var files = _services.CollectionFiles;
        var path = request.Path;
        CollectionEditResult result;
        using (Collections.PauseWatching())
        {
            result = await Task.Run(() => CollectionEditor.SaveRequestAsync(request, content, files, CancellationToken.None)).ConfigureAwait(true);
            await Collections.ReadAgainAsync(old.Directory).ConfigureAwait(true);
        }

        var collection = Collections.Open.FirstOrDefault(c => string.Equals(c.Directory, old.Directory, StringComparison.Ordinal));
        if (collection is null || !Tabs.Contains(tab) || tab.CollectionPath != path)
        {
            return result.Error;
        }

        if (!result.Succeeded)
        {
            // Most often the file changed outside INU: the tab says what changed, and offers to reload.
            await BringUpToDateAsync(tab, old, collection).ConfigureAwait(true);
            return result.Error;
        }

        if (collection.FindItem(path) is CollectionRequest saved)
        {
            var prepared = await PrepareAsync(collection, saved, CancellationToken.None).ConfigureAwait(true);
            if (prepared.Request is { } now && Tabs.Contains(tab) && tab.CollectionPath == path)
            {
                tab.TakeFile(collection, saved, now);
            }
        }

        return null;
    }

    /// <summary>
    /// A collection's files changed outside INU, and it has been read again (decision 96). Each tab
    /// opened from it is compared with what its file now sends: one that would send the same only
    /// takes the new name and notes; one that hasn't been edited, and isn't sending, is opened again
    /// from the file, keeping its response; one with edits, or sending, says what changed and
    /// offers to reload; one whose file is gone or can't be read says so and keeps what it has.
    /// </summary>
    private async Task OnCollectionChangedOutsideAsync(CollectionTree old, CollectionTree collection)
    {
        var prefix = collection.Directory + Path.DirectorySeparatorChar;
        foreach (var tab in Tabs.Where(t => t.CollectionPath?.StartsWith(prefix, StringComparison.Ordinal) == true).ToList())
        {
            await BringUpToDateAsync(tab, old, collection).ConfigureAwait(true);
        }
    }

    private async Task BringUpToDateAsync(RequestTabViewModel tab, CollectionTree old, CollectionTree collection)
    {
        var path = tab.CollectionPath!;
        var file = Path.GetFileName(path);
        switch (collection.FindItem(path))
        {
            case CollectionBrokenFile broken:
                tab.ShowFileChange($"{file} changed outside INU and can't be read now ({broken.Error}). This tab keeps the request as it is.", pending: null);
                return;
            case not CollectionRequest:
                tab.ShowFileChange($"{file} was deleted or moved outside INU. This tab keeps the request as it is, and takes the file up again if it comes back.", pending: null);
                return;
        }

        var request = (CollectionRequest)collection.FindItem(path)!;
        var prepared = await PrepareAsync(collection, request, CancellationToken.None).ConfigureAwait(true);
        if (!Tabs.Contains(tab) || tab.CollectionPath != path)
        {
            return;
        }

        if (prepared.Request is not { } now)
        {
            tab.ShowFileChange($"{file} changed outside INU, and INU can't send it as it is now: {prepared.Error} This tab keeps the request as it is.", pending: null);
            return;
        }

        var reload = new FileReload(collection, request, now);
        if (tab.FileRequest is { } before && CollectionRequestContent.Of(before) == CollectionRequestContent.Of(request))
        {
            // The request's own file says what the tab was up to date with: the tab takes the new
            // read, keeping its edits, and only what its folders or collection give it changes.
            var sendsTheSame = tab.OpenedFrom is { } sent && now.SendsSameAs(sent);
            var edited = tab.HasEdits;
            tab.TakeFile(collection, request, now);
            if (!sendsTheSame)
            {
                var changed = WhatChanged(old, collection, request);
                tab.ShowFileChange(edited ? $"{char.ToUpperInvariant(changed[0])}{changed[1..]} changed outside INU. What it gives this request is up to date above, and this tab's edits are kept." : $"Reloaded, because {changed} changed outside INU.", pending: null);
            }
            else
            {
                tab.ShowFileChange(null, pending: null);
            }

            return;
        }

        var what = WhatChanged(old, collection, request);
        if (!tab.HasEdits && !tab.IsSending)
        {
            await ReplaceFromFileAsync(tab, reload, $"Reloaded, because {what} changed outside INU.", what).ConfigureAwait(true);
            return;
        }

        tab.ShowFileChange(tab.IsSending ? SendingMessage(what) : EditedMessage(what), reload);
    }

    private static string EditedMessage(string what) =>
        $"Changed outside INU since this tab opened: {what}. This tab has edits: reload it from the file and lose them, or keep them.";

    private static string SendingMessage(string what) =>
        $"Changed outside INU while this request was sending: {what}. Reload it from the file once the send is done, or keep what the tab has.";

    /// <summary>Which file's change made the request send something else, for people: the request's own, a folder's, the collection's, or its body's.</summary>
    private static string WhatChanged(CollectionTree old, CollectionTree collection, CollectionRequest request)
    {
        if (old.FindItem(request.Path) is not CollectionRequest before || before.File.Source != request.File.Source)
        {
            return Path.GetFileName(request.Path);
        }

        var folders = request.Parent?.PathFromRoot() ?? [];
        for (var i = folders.Count - 1; i >= 1; i--)
        {
            var folder = folders[i];
            if ((old.FindItem(folder.Path) as CollectionFolder)?.File?.Source != folder.File?.Source)
            {
                return $"the {Path.GetFileName(folder.File?.Path) ?? "folder file"} of {folder.Name}";
            }
        }

        return old.File.Source != collection.File.Source
            ? $"the {Path.GetFileName(collection.File.Path)} of {collection.Name}"
            : "the file its body sends";
    }

    /// <summary>The tab's "Reload from file": opened again as the file now has it, keeping its response.</summary>
    public async Task ReloadFromFileAsync(RequestTabViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (tab.PendingReload is { } reload && !tab.IsSending)
        {
            await ReplaceFromFileAsync(tab, reload, notice: null, asked: true).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Swaps <paramref name="tab"/> for one opened from <paramref name="prepared"/>, in its place,
    /// with its response. If it was edited, or started sending, while the new tab was built, the
    /// reload is offered instead, so nothing typed meanwhile is lost.
    /// </summary>
    /// <param name="asked">The user chose Reload from file, so the tab's edits are meant to go.</param>
    private async Task ReplaceFromFileAsync(RequestTabViewModel tab, FileReload reload, string? notice, string? what = null, bool asked = false)
    {
        var path = reload.Request.Path;
        var fresh = await RequestTabViewModel.FromCollectionAsync(this, reload.Collection, reload.Request, reload.Prepared).ConfigureAwait(true);
        var index = Tabs.IndexOf(tab);
        if (index < 0 || tab.IsSending || (!asked && tab.HasEdits))
        {
            fresh.Release();
            if (index >= 0 && !asked)
            {
                tab.ShowFileChange(tab.IsSending ? SendingMessage(what ?? Path.GetFileName(path)) : EditedMessage(what ?? Path.GetFileName(path)), reload);
            }

            return;
        }

        fresh.TakeResponse(tab);
        fresh.ShowFileChange(notice, pending: null);
        var selected = SelectedTab == tab;
        Tabs[index] = fresh;
        tab.Release();
        if (selected)
        {
            SelectedTab = fresh;
        }
    }

    /// <summary>
    /// "Paste curl…" (Ctrl+Shift+V, or Cmd+Shift+V on macOS): the panel for a curl command, which
    /// opens it in a new tab as <c>inu send</c> would send it (decision 138).
    /// </summary>
    [RelayCommand]
    private void OpenPasteCurl()
    {
        if (IsPanelOpen)
        {
            return;
        }

        PasteCurl = new PasteCurlViewModel(
            _services.CollectionFiles,
            OpenPastedAsync,
            closed => PasteCurl = PasteCurl == closed ? null : PasteCurl);
    }

    /// <summary>
    /// "Import…" beside Open collection: a Postman export brought in as a new Bruno collection,
    /// opened in the sidebar, with a report of what isn't as it was in Postman (M13b, decision 153).
    /// </summary>
    [RelayCommand]
    private void OpenImportCollection()
    {
        if (IsPanelOpen)
        {
            return;
        }

        ImportCollection = new ImportCollectionViewModel(
            _services.CollectionFiles,
            _services.OpenFiles,
            _services.Folders,
            directory => Collections.OpenAsync(directory),
            closed =>
            {
                _importLocation = closed.ImportedTo ?? _importLocation;
                ImportCollection = ImportCollection == closed ? null : ImportCollection;
            },
            _importLocation);
    }

    /// <summary>A pasted command's request in a new tab, in place of an empty one nobody has typed into.</summary>
    private async Task OpenPastedAsync(PastedCurl pasted)
    {
        var tab = await RequestTabViewModel.FromCurlAsync(this, pasted).ConfigureAwait(true);
        if (SelectedTab is { } current && IsUntouched(current))
        {
            Tabs[Tabs.IndexOf(current)] = tab;
        }
        else
        {
            Tabs.Add(tab);
        }

        SelectedTab = tab;
    }

    [RelayCommand]
    private void NewTab()
    {
        var tab = new RequestTabViewModel(this);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    /// <summary>New tab's GraphQL choice (M30): a tab with the query editor, POST, and the caret in the query.</summary>
    [RelayCommand]
    private void NewGraphQLTab()
    {
        var tab = RequestTabViewModel.NewGraphQL(this);
        Tabs.Add(tab);
        SelectedTab = tab;
    }

    /// <summary>
    /// Closes a tab: its button, a middle click on it, or Ctrl+W (Cmd+W) for the one selected. A
    /// collection tab with edits its file doesn't have asks first (decision 124), the check run off
    /// the UI thread: Save writes them and closes it, Don't save closes it, Cancel leaves it. A save
    /// that's refused (the file changed outside INU) keeps the tab open, its edits and the notice
    /// saying why in it. History and new tabs close at once, as before.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CloseTabAsync(RequestTabViewModel? tab)
    {
        tab ??= SelectedTab;
        if (tab is null || !tab.IsCollectionRequest)
        {
            if (tab is not null)
            {
                CloseNow(tab);
            }

            return;
        }

        if (!_closing.Add(tab))
        {
            return;
        }

        try
        {
            if (await tab.HasUnsavedEditsAsync().ConfigureAwait(true))
            {
                if (!Tabs.Contains(tab) || IsPanelOpen)
                {
                    // Gone meanwhile, or quitting (or another panel) is asking: that one decides.
                    return;
                }

                SelectedTab = tab;
                var choice = await AskAsync([tab], quitting: false).ConfigureAwait(true);
                if (choice == UnsavedEditsChoice.Cancel || (choice == UnsavedEditsChoice.Save && (await SaveEachAsync([tab]).ConfigureAwait(true)).Count > 0))
                {
                    return;
                }
            }

            if (Tabs.Contains(tab))
            {
                CloseNow(tab);
            }
        }
        finally
        {
            _closing.Remove(tab);
        }
    }

    private void CloseNow(RequestTabViewModel tab)
    {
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

    /// <summary>
    /// Whether closing the window can go ahead at once: no collection tab is open, so nothing can
    /// have edits to ask about. Otherwise the window waits for <see cref="ConfirmQuitAsync"/>.
    /// </summary>
    public bool CanQuitWithoutAsking => QuitConfirmed || !Tabs.Any(t => t.IsCollectionRequest);

    /// <summary>
    /// Closing the window, Cmd+Q on macOS, or the system asking INU to quit (decision 124): with
    /// collection tabs whose files don't have their edits, asks once, listing them. Save all writes
    /// each; one refused leaves INU open with that tab selected and saying why. Don't save quits
    /// without writing, and Cancel doesn't quit. Returns whether INU should quit; once it has said
    /// yes it says yes at once, so the window's close and the shutdown after it don't ask twice.
    /// </summary>
    public async Task<bool> ConfirmQuitAsync()
    {
        if (QuitConfirmed)
        {
            return true;
        }

        if (_askingToQuit)
        {
            return false;
        }

        _askingToQuit = true;
        try
        {
            var edited = new List<RequestTabViewModel>();
            foreach (var tab in Tabs.Where(t => t.IsCollectionRequest).ToList())
            {
                if (await tab.HasUnsavedEditsAsync().ConfigureAwait(true))
                {
                    edited.Add(tab);
                }
            }

            edited.RemoveAll(t => !Tabs.Contains(t));
            if (edited.Count > 0)
            {
                // Quitting is asked over whatever else was open: a tab's own question gives way, and
                // the other panels close as they would have when INU quit without asking.
                UnsavedEdits?.Abandon();
                UnsavedEdits = null;
                SaveToCollection?.CloseCommand.Execute(null);
                RequestFile?.CloseCommand.Execute(null);
                Variables?.CloseCommand.Execute(null);
                OAuth2Profiles?.CloseCommand.Execute(null);
                PasteCurl?.CloseCommand.Execute(null);
                ImportCollection?.CloseCommand.Execute(null);

                var choice = await AskAsync(edited, quitting: true).ConfigureAwait(true);
                if (choice == UnsavedEditsChoice.Cancel)
                {
                    return false;
                }

                if (choice == UnsavedEditsChoice.Save && await SaveEachAsync(edited).ConfigureAwait(true) is [var refused, ..])
                {
                    SelectedTab = refused;
                    return false;
                }
            }

            QuitConfirmed = true;
            return true;
        }
        finally
        {
            _askingToQuit = false;
        }
    }

    /// <summary>Shows the panel over the window and waits for the choice. Save keeps it open, saying so, until the caller is done.</summary>
    private async Task<UnsavedEditsChoice> AskAsync(IReadOnlyList<RequestTabViewModel> tabs, bool quitting)
    {
        var panel = new UnsavedEditsViewModel(tabs, quitting);
        UnsavedEdits = panel;
        var choice = await panel.Choice.ConfigureAwait(true);
        if (choice != UnsavedEditsChoice.Save && UnsavedEdits == panel)
        {
            UnsavedEdits = null;
        }

        panel.IsSaving = choice == UnsavedEditsChoice.Save;
        return choice;
    }

    /// <summary>
    /// Saves each tab's edits into its file, one after another, and closes the panel. Returns the
    /// tabs whose save was refused: each keeps its edits, and says why.
    /// </summary>
    private async Task<IReadOnlyList<RequestTabViewModel>> SaveEachAsync(IReadOnlyList<RequestTabViewModel> tabs)
    {
        var refused = new List<RequestTabViewModel>();
        try
        {
            foreach (var tab in tabs)
            {
                if (Tabs.Contains(tab) && !await tab.SaveEditsAsync().ConfigureAwait(true))
                {
                    refused.Add(tab);
                }
            }
        }
        finally
        {
            UnsavedEdits = null;
        }

        return refused;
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
    private Task OpenEntryAsync(HistoryItemViewModel? item) => item is null ? Task.CompletedTask : OpenHistoryIdAsync(item.Id);

    /// <summary>
    /// Opens the entry with this id, from the sidebar, from <c>inu open</c>, or from <c>--open</c>.
    /// An id that isn't one, or that history no longer has, is shown as an error, never thrown.
    /// </summary>
    public async Task OpenHistoryIdAsync(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!HistoryIds.IsWellFormed(id))
        {
            OpenError = $"INU was asked to open '{id}', which isn't a history id. Ids are 8 characters of 0-9 and a-f, as inu history lists them.";
            return;
        }

        if (_services.History is not { } options)
        {
            return;
        }

        var existing = Tabs.FirstOrDefault(t => t.HistoryId == id && !t.IsSending);
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var store = new HistoryStore(options);
        var got = await Task.Run(() => store.GetAsync(id, CancellationToken.None)).ConfigureAwait(true);
        if (!got.Succeeded || got.Entry is null)
        {
            OpenError = got.Error is { } error
                ? $"Couldn't open history entry {id}: {error}"
                : $"History entry {id} is no longer in history. It may have been pruned to keep history within its limits.";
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

    /// <summary>
    /// A collection row was chosen: a folder opens or closes, and a request opens in a tab, ready
    /// to send. A request already open, and not sending, is selected instead of opened twice.
    /// </summary>
    [RelayCommand]
    private async Task OpenCollectionRowAsync(CollectionRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsExpandable)
        {
            Collections.Toggle(row);
            return;
        }

        if (row.Item is CollectionRequest request)
        {
            await OpenCollectionRequestAsync(row.Collection, request).ConfigureAwait(true);
        }
    }

    /// <summary>Opens a collection's request in a tab, or selects the tab it's already in.</summary>
    private async Task OpenCollectionRequestAsync(CollectionTree collection, CollectionRequest request)
    {
        var existing = Tabs.FirstOrDefault(t => t.CollectionPath == request.Path && !t.IsSending);
        if (existing is not null)
        {
            SelectedTab = existing;
            return;
        }

        var prepared = await PrepareAsync(collection, request, CancellationToken.None).ConfigureAwait(true);
        if (prepared.Request is null)
        {
            OpenError = prepared.Error;
            return;
        }

        OpenError = null;
        var tab = await RequestTabViewModel.FromCollectionAsync(this, collection, request, prepared.Request).ConfigureAwait(true);
        if (SelectedTab is { } current && IsUntouched(current))
        {
            Tabs[Tabs.IndexOf(current)] = tab;
        }
        else
        {
            Tabs.Add(tab);
        }

        SelectedTab = tab;
    }

    public async ValueTask DisposeAsync()
    {
        UnsavedEdits?.Abandon();
        SaveToCollection?.CloseCommand.Execute(null);
        RequestFile?.CloseCommand.Execute(null);
        Variables?.CloseCommand.Execute(null);
        OAuth2Profiles?.CloseCommand.Execute(null);
        PasteCurl?.CloseCommand.Execute(null);
        ImportCollection?.CloseCommand.Execute(null);
        foreach (var tab in Tabs.Where(t => t.SendCancelCommand.CanExecute(null)))
        {
            tab.SendCancelCommand.Execute(null);
        }

        foreach (var tab in Tabs)
        {
            tab.Release();
        }

        await History.DisposeAsync().ConfigureAwait(false);
        await Collections.DisposeAsync().ConfigureAwait(false);

        // A schema the window showed as fetched, or a forget, still reaches the database (decision 148).
        if (_schemas is { } schemas)
        {
            await schemas.WhenWrittenAsync().ConfigureAwait(false);
        }

        // Stop listening, so the next INU can (on macOS and Linux this deletes the socket file).
        await _stopListening.CancelAsync().ConfigureAwait(false);
        if (_listening is not null)
        {
            await _listening.ConfigureAwait(false);
        }

        if (_listener is not null)
        {
            await _listener.DisposeAsync().ConfigureAwait(false);
        }

        _stopListening.Dispose();
    }

    /// <summary>An HTTP tab nobody has typed into, which opening something replaces. A GraphQL tab was chosen, so it stays.</summary>
    private static bool IsUntouched(RequestTabViewModel tab) =>
        tab.HistoryId is null && tab.CollectionPath is null && !tab.HasResponse && !tab.IsSending && string.IsNullOrEmpty(tab.Url) && tab.Body.TextLength == 0
        && tab.KeptBody is null && !tab.ShowsGraphQLBody && tab.GraphQLQuery.TextLength == 0 && tab.GraphQLVariables.TextLength == 0;
}
