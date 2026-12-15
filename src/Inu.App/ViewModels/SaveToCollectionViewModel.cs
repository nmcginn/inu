using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Collections;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>A folder a request can be saved into: "Orders API › Users".</summary>
public sealed record CollectionFolderChoice(CollectionTree Collection, CollectionFolder Folder, string Display);

/// <summary>
/// "Save to collection" (PLAN §4.7, decision 94): a history entry into a folder of an open
/// collection, as a new request file, through the same <see cref="CollectionSaver"/> as
/// <c>inu save</c>, so the file and every note are the same from either front end. The entry is
/// read and the file written off the UI thread. What it saves is the entry, the request as it was
/// sent; a tab edited since says so rather than saving something that was never sent.
/// </summary>
public sealed partial class SaveToCollectionViewModel : ObservableObject, IDisposable
{
    private readonly string _entryId;
    private readonly HistoryStore _store;
    private readonly IFileSystem _files;
    private readonly CollectionsViewModel _collections;
    private readonly TimeZoneInfo _localZone;
    private readonly Action<SaveToCollectionViewModel> _closed;
    private readonly CancellationTokenSource _cancel = new();
    private readonly (RequestSpec Request, SendOptions Options)? _editor;
    private readonly bool _fromTab;
    private readonly GraphQLBodyParts? _graphQL;
    private HistoryEntry? _entry;
    private Task _saving = Task.CompletedTask;
    private bool _nameTyped;
    private bool _suggesting;
    private bool _closedOnce;

    /// <param name="entryId">The history entry to save.</param>
    /// <param name="editor">
    /// For a tab: the request its editor describes now, or <c>null</c> when it can't be sent as it
    /// stands; compared with the entry so edits made since the send are never lost silently.
    /// </param>
    /// <param name="fromTab">Saving a tab's last send, rather than an entry chosen in the sidebar.</param>
    /// <param name="startIn">The folder to offer first, when it's in an open collection.</param>
    /// <param name="graphQL">A GraphQL tab's query and variables (M30), so its send is saved as a GraphQL request.</param>
    internal SaveToCollectionViewModel(
        string entryId,
        HistoryStore store,
        IFileSystem files,
        CollectionsViewModel collections,
        TimeZoneInfo localZone,
        (RequestSpec Request, SendOptions Options)? editor,
        bool fromTab,
        string? startIn,
        Action<SaveToCollectionViewModel> closed,
        GraphQLBodyParts? graphQL = null)
    {
        _graphQL = graphQL;
        _entryId = entryId;
        _store = store;
        _files = files;
        _collections = collections;
        _localZone = localZone;
        _editor = editor;
        _fromTab = fromTab;
        _closed = closed;
        RefreshFolders(startIn);

        // Collections still reopening from the last session, or one opened from here, join the list.
        _collections.Rows.CollectionChanged += OnRowsChanged;
        Loading = LoadAsync();
    }

    /// <summary>Reading the entry, started at once; for tests.</summary>
    internal Task Loading { get; }

    /// <summary>The method and URL being saved.</summary>
    [ObservableProperty]
    public partial string? What { get; private set; }

    /// <summary>Which entry, from where, and when.</summary>
    [ObservableProperty]
    public partial string? Origin { get; private set; }

    /// <summary>Said when the tab has changed since the send being saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEditedNote))]
    public partial string? EditedNote { get; private set; }

    public bool HasEditedNote => EditedNote is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolders), nameof(HasNoCollections))]
    public partial IReadOnlyList<CollectionFolderChoice> Folders { get; private set; } = [];

    public bool HasFolders => Folders.Count > 0;

    public bool HasNoCollections => Folders.Count == 0;

    /// <summary>Whether there's a folder dialog to open a collection with.</summary>
    public bool CanOpenCollection => _collections.CanPick;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyPropertyChangedFor(nameof(FileHint))]
    public partial CollectionFolderChoice? SelectedFolder { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyPropertyChangedFor(nameof(FileHint))]
    public partial string Name { get; set; } = "";

    /// <summary>Why the name typed can't be a request file, as it's typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameProblem), nameof(FileHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? NameProblem { get; private set; }

    public bool HasNameProblem => NameProblem is not null;

    /// <summary>The file the request will be: "users/GET 42.yml in Orders API".</summary>
    public string? FileHint => SelectedFolder is { } folder && Name.Trim().Length > 0 && NameProblem is null
        ? $"Saved as {RelativeFile(folder, FileName(Name))} in {folder.Collection.Name}."
        : null;

    /// <summary>Why the entry couldn't be read or the request couldn't be saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsLoaded { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    /// <summary>The new request file, once saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSaved), nameof(IsEditing))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string? SavedFile { get; private set; }

    public bool IsSaved => SavedFile is not null;

    public bool IsEditing => SavedFile is null;

    [ObservableProperty]
    public partial string? SavedText { get; private set; }

    /// <summary>Secrets left out, and every way the saved request differs from the one sent (decision 92).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    public partial IReadOnlyList<string> Notes { get; private set; } = [];

    public bool HasNotes => Notes.Count > 0;

    private bool CanSave => IsLoaded && !IsSaving && !IsSaved && SelectedFolder is not null && Name.Trim().Length > 0 && NameProblem is null;

    partial void OnNameChanged(string value)
    {
        _nameTyped |= !_suggesting;
        CheckName();
    }

    /// <summary>The name as typed, against the rules for a file in the chosen folder's collection, which differ a little for <c>.bru</c> (decision 121).</summary>
    private void CheckName()
    {
        var name = TrimExtension(Name);
        NameProblem = name.Trim().Length == 0
            ? null
            : CollectionSaver.NameProblem(name, Extension) ?? (SelectedFolder is { } folder ? CollectionEditor.DisplayNameProblem(name, folder.Collection) : null);
    }

    partial void OnSelectedFolderChanged(CollectionFolderChoice? value)
    {
        CheckName();
        // A name INU suggested follows the folder, so it's never one already taken there.
        if (!_nameTyped && IsLoaded)
        {
            Suggest();
        }
    }

    private async Task LoadAsync()
    {
        var token = _cancel.Token;
        try
        {
            var (got, edited) = await Task.Run(
                async () =>
                {
                    var result = await _store.GetAsync(_entryId, token).ConfigureAwait(false);
                    return (result, result.Entry is { } e && _fromTab && IsEditedSince(e, _editor));
                },
                token).ConfigureAwait(true);

            if (got.Entry is not { } entry)
            {
                Error = got.Error is { } error
                    ? $"Couldn't read history entry {_entryId}: {error}"
                    : $"History entry {_entryId} is no longer in history, so there's nothing to save. It may have been pruned to keep history within its limits.";
                return;
            }

            if (_closedOnce)
            {
                entry.Dispose();
                return;
            }

            _entry = entry;
            var request = entry.Request;
            What = $"{request.Method} {request.Url}";
            var when = TimeZoneInfo.ConvertTime(entry.StartedAt, _localZone).ToString("MMM d 'at' HH:mm:ss", CultureInfo.CurrentCulture);
            Origin = $"History entry {entry.Id}, sent from {(entry.Source == HistorySource.Cli ? "the CLI" : "INU")} on {when}.";
            if (edited)
            {
                EditedNote = $"This saves the request as it was sent on {when}. The tab has changed since, and those changes aren't saved: send it first to save them.";
            }

            IsLoaded = true;
            Suggest();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closed before the entry was read.
        }
    }

    /// <summary>Writes the file off the UI thread, then reads the collection again and selects the new request in the sidebar.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_entry is not { } entry || SelectedFolder is not { } folder)
        {
            return;
        }

        var name = Name;
        var token = _cancel.Token;
        IsSaving = true;
        Error = null;

        // INU's own change, so the check for changes made outside INU waits until it's done (decision 96).
        using var paused = _collections.PauseWatching();
        try
        {
            var saving = Task.Run(() => CollectionSaver.SaveHistoryEntryAsync(entry, folder.Folder.Path, name, _files, _graphQL, token), token);
            _saving = saving;
            var result = await saving.ConfigureAwait(true);
            if (result.FilePath is not { } file)
            {
                Error = result.Error;
                return;
            }

            Notes = result.Notes;
            SavedText = $"Saved as {RelativeFile(folder, Path.GetFileName(file))} in {folder.Collection.Name}."
                + (result.Notes.Count == 0 ? " Nothing about it differs from the request that was sent." : "");
            SavedFile = file;

            // The sidebar shows it, selected, so the next save offers the same folder.
            await _collections.ReadAgainAsync(folder.Collection.Directory).ConfigureAwait(true);
            _collections.Reveal(file);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelled: CollectionSaver leaves no file behind.
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Opens a collection with the folder dialog, and offers its root.</summary>
    [RelayCommand]
    private async Task OpenCollectionAsync()
    {
        var before = _collections.Open.ToList();
        await _collections.PickCommand.ExecuteAsync(null).ConfigureAwait(true);
        var opened = _collections.Open.FirstOrDefault(c => !before.Contains(c));
        RefreshFolders(opened?.Root.Path ?? SelectedFolder?.Folder.Path);
        if (_collections.Error is { } error)
        {
            Error = error;
        }
    }

    /// <summary>Cancel, Escape, or Done: stops anything under way and gives the entry back.</summary>
    [RelayCommand]
    private void Close()
    {
        if (_closedOnce)
        {
            return;
        }

        _closedOnce = true;
        _collections.Rows.CollectionChanged -= OnRowsChanged;
        _cancel.Cancel();

        // The entry may hold body files; a save still writing reads from it until it stops.
        var entry = _entry;
        _entry = null;
        _ = _saving.ContinueWith(
            _ =>
            {
                entry?.Dispose();
                _cancel.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        _closed(this);
    }

    /// <summary>The same as closing it.</summary>
    public void Dispose() => Close();

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsSaved && !IsSaving)
        {
            RefreshFolders(SelectedFolder?.Folder.Path);
        }
    }

    /// <summary>
    /// Every folder of every open collection, YAML and <c>.bru</c> alike (decision 121), in the
    /// sidebar's order, keeping the one chosen.
    /// </summary>
    private void RefreshFolders(string? select)
    {
        var choices = new List<CollectionFolderChoice>();
        foreach (var collection in _collections.Open)
        {
            Walk(collection, collection.Root, collection.Name);
        }

        void Walk(CollectionTree collection, CollectionFolder folder, string display)
        {
            choices.Add(new CollectionFolderChoice(collection, folder, display));
            foreach (var child in folder.Items.OfType<CollectionFolder>())
            {
                Walk(collection, child, $"{display} › {child.Name}");
            }
        }

        if (choices.Count == Folders.Count && choices.Select(c => c.Folder.Path).SequenceEqual(Folders.Select(c => c.Folder.Path), StringComparer.Ordinal)
            && SelectedFolder is not null && string.Equals(SelectedFolder.Folder.Path, select, StringComparison.Ordinal))
        {
            return;
        }

        Folders = choices;
        SelectedFolder = choices.FirstOrDefault(c => string.Equals(c.Folder.Path, select, StringComparison.Ordinal)) ?? choices.FirstOrDefault();
    }

    private void Suggest()
    {
        if (_entry is not { } entry || _nameTyped)
        {
            return;
        }

        var taken = SelectedFolder?.Folder.Items.Where(i => i is not CollectionFolder).Select(i => Path.GetFileName(i.Path)) ?? [];
        _suggesting = true;
        try
        {
            Name = CollectionSaver.SuggestName(entry.Request.Method, entry.Request.Url, taken, Extension);
        }
        finally
        {
            _suggesting = false;
        }
    }

    /// <summary>Whether the tab's editor now describes a different request, or different options, from the entry it would save.</summary>
    private static bool IsEditedSince(HistoryEntry entry, (RequestSpec Request, SendOptions Options)? editor)
    {
        var sent = entry.Request;
        if (editor is not { } now)
        {
            // The editor can't send as it stands (its URL cleared, say), so it has changed;
            // unless history kept only part of the body, which is why it can't.
            return sent.IsComplete;
        }

        var options = entry.Options;
        return !(sent.Method == now.Request.Method
            && sent.Url == now.Request.Url
            && sent.Headers.SequenceEqual(now.Request.Headers)
            && sent.IsComplete
            && sent.Body.Content.ReadAll().Span.SequenceEqual(now.Request.Body.Span)
            && options.FollowRedirects == now.Options.FollowRedirects
            && options.TimeoutMs == now.Options.TimeoutMs
            && options.AllowInvalidCertificates == now.Options.AllowInvalidCertificates);
    }

    /// <summary>The request files' extension in the folder chosen: <c>.yml</c>, or <c>.bru</c> in a <c>.bru</c> collection.</summary>
    private string Extension => SelectedFolder?.Collection.RequestExtension ?? ".yml";

    private string TrimExtension(string name) =>
        name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : name;

    private string FileName(string name) => TrimExtension(name) + Extension;

    private static string RelativeFile(CollectionFolderChoice folder, string file) =>
        Path.GetRelativePath(folder.Collection.Directory, Path.Join(folder.Folder.Path, file)).Replace('\\', '/');
}
