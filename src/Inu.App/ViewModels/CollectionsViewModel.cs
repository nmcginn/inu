using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Collections;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>What a row in the collections list is.</summary>
public enum CollectionRowKind
{
    Collection,
    Folder,
    Request,
    Broken,
}

/// <summary>
/// One visible row of the collections tree. The tree is shown as a flat, virtualised list of the
/// rows currently expanded into view (decision 85), so a folder of 2,000 requests costs only the
/// rows on screen to show.
/// </summary>
public sealed partial class CollectionRowViewModel : ObservableObject
{
    private const double IndentPerLevel = 14;

    internal CollectionRowViewModel(CollectionTree collection, CollectionItem item, CollectionRowKind kind, int depth)
    {
        Collection = collection;
        Item = item;
        Kind = kind;
        Depth = depth;
        Name = kind == CollectionRowKind.Collection ? collection.Name : item.Name;
        Method = item is CollectionRequest request
            ? request.Kind switch
            {
                CollectionRequestKind.GraphQL => "GQL",
                CollectionRequestKind.Grpc => "gRPC",
                CollectionRequestKind.WebSocket => "WS",
                _ => request.Method.Length > 6 ? request.Method[..6] : request.Method,
            }
            : "";
    }

    /// <summary>The collection as last read; a row that reads the same after a reload is pointed at the new read.</summary>
    public CollectionTree Collection { get; private set; }

    public CollectionItem Item { get; private set; }

    public CollectionRowKind Kind { get; }

    public int Depth { get; }

    public string Name { get; }

    /// <summary>The request's method, or what kind of request it is when it isn't HTTP.</summary>
    public string Method { get; }

    /// <summary>Built when first shown, so a row costs little to make.</summary>
    public string ToolTip => _toolTip ??= Item switch
    {
        CollectionBrokenFile broken => broken.Error.ToString(),
        CollectionRequest r => $"{r.Method} {r.Url}\n{Path.GetRelativePath(Collection.Directory, r.Path)}",
        _ when Kind == CollectionRowKind.Collection => $"{Collection.Directory}\n{Collection.RequestCount} requests" + (Collection.BrokenFiles.Count > 0 ? $", {Collection.BrokenFiles.Count} files that couldn't be read" : ""),
        _ => Path.GetRelativePath(Collection.Directory, Item.Path),
    };

    private string? _toolTip;

    public Avalonia.Thickness Indent => new(Depth * IndentPerLevel, 0, 0, 0);

    public bool IsExpandable => Kind is CollectionRowKind.Collection or CollectionRowKind.Folder;

    public bool IsRequest => Kind == CollectionRowKind.Request;

    public bool IsBroken => Kind == CollectionRowKind.Broken;

    public bool IsCollection => Kind == CollectionRowKind.Collection;

    public Avalonia.Media.FontWeight NameWeight => IsCollection ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;

    /// <summary>A broken file's error, shown under its name.</summary>
    public string? Error => (Item as CollectionBrokenFile)?.Error.Message is { } message
        ? (Item is CollectionBrokenFile { Error.Line: > 0 } b ? $"Line {b.Error.Line}, column {b.Error.Column}: {message}" : message)
        : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Glyph), nameof(Prefix))]
    public partial bool IsExpanded { get; internal set; }

    public string Glyph => IsBroken ? "!" : !IsExpandable ? "" : IsExpanded ? "▾" : "▸";

    /// <summary>The method a request's row is coloured by; nothing for a folder's expander or a broken file's mark.</summary>
    public string? MethodTint => IsRequest ? Method : null;

    /// <summary>What goes before the name: the expander, the method, or the broken file's mark.</summary>
    public string Prefix => IsRequest ? Method + " " : Glyph + " ";

    /// <summary>The folder whose items are under this row when expanded.</summary>
    internal CollectionFolder? Folder => Kind == CollectionRowKind.Collection ? Collection.Root : Item as CollectionFolder;

    /// <summary>Whether <paramref name="other"/>, built from another read, shows exactly what this row shows, in the same place.</summary>
    internal bool LooksLike(CollectionRowViewModel other) =>
        Kind == other.Kind && Depth == other.Depth && IsExpanded == other.IsExpanded && Name == other.Name && Method == other.Method
        && string.Equals(Item.Path, other.Item.Path, StringComparison.Ordinal) && Error == other.Error;

    /// <summary>Points the row at a new read of its collection, which shows it the same (decision 96).</summary>
    internal void Retarget(CollectionRowViewModel other)
    {
        Collection = other.Collection;
        Item = other.Item;
        if (_toolTip is not null)
        {
            _toolTip = null;
            OnPropertyChanged(nameof(ToolTip));
        }
    }
}

/// <summary>
/// The collections in the sidebar: opening one (off the UI thread), browsing its tree, and closing
/// it. Which are open is saved in settings, and they open again at the next start (decision 84).
/// While the window is visible it checks every few seconds, and when the window comes to the
/// front, whether an open collection's files changed outside INU, and reads one that did again
/// (decision 96).
/// </summary>
public sealed partial class CollectionsViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IFolderPicker? _folders;
    private readonly IFileSystem _fileSystem;
    private readonly Action<IReadOnlyList<string>> _saveOpen;
    private readonly Func<CollectionTree, CollectionTree, Task>? _changedOutside;
    private readonly List<CollectionTree> _open = [];

    /// <summary>The folders expanded, by path, so collapsing a parent or reading a collection again keeps them so.</summary>
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private int _opening;

    /// <summary>
    /// Counts every start and end of a read, a close, and a change INU makes, so a check that
    /// began before one of them never applies what it found (decision 96).
    /// </summary>
    private int _generation;

    /// <summary>Changes INU is making to collection files; checking waits until there are none.</summary>
    private int _paused;

    /// <summary>The check running now, if any; a check asked for meanwhile waits for it and runs after it.</summary>
    private Task? _check;

    /// <summary>A check was asked for while one was running, so another runs when it finishes.</summary>
    private bool _checkAgain;

    /// <summary>A collection that couldn't be read again, what its files looked like then, and why, so it isn't read again until they change.</summary>
    private readonly Dictionary<CollectionTree, (CollectionSnapshot Seen, string Error)> _failed = new(ReferenceEqualityComparer.Instance);

    private readonly CancellationTokenSource _stopWatching = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private Task? _watching;
    private volatile bool _active = true;
    private volatile bool _closed;

    /// <param name="changedOutside">
    /// Called on the UI thread after a collection whose files changed outside INU has been read
    /// again, with the read it replaced and the new one, so the window can bring its tabs up to date.
    /// </param>
    public CollectionsViewModel(IFolderPicker? folders, IFileSystem fileSystem, Action<IReadOnlyList<string>> saveOpen, Func<CollectionTree, CollectionTree, Task>? changedOutside = null)
    {
        _folders = folders;
        _fileSystem = fileSystem;
        _saveOpen = saveOpen;
        _changedOutside = changedOutside;
    }

    /// <summary>How many times a collection has been read again because its files changed outside INU. Tests wait on it.</summary>
    [ObservableProperty]
    public partial int ChangesTakenIn { get; private set; }

    /// <summary>The rows in view: each open collection, and the folders under it that are expanded.</summary>
    public RowList Rows { get; } = [];

    public IReadOnlyList<CollectionTree> Open => _open;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial CollectionRowViewModel? SelectedRow { get; set; }

    public bool HasSelection => SelectedRow is not null;

    /// <summary>Why the last collection couldn't be opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsOpening { get; private set; }

    public bool IsEmpty => _open.Count == 0 && !IsOpening;

    public bool CanPick => _folders is not null;

    /// <summary>Asks for a folder and opens the collection in it.</summary>
    [RelayCommand]
    private async Task PickAsync()
    {
        if (_folders is null)
        {
            return;
        }

        var path = await _folders.PickAsync("Open a Bruno collection").ConfigureAwait(true);
        if (path is not null)
        {
            await OpenAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Opens the collection rooted at <paramref name="directory"/>, reading every file off the UI
    /// thread. One already open is read again and keeps its place. A failure is shown, never thrown.
    /// </summary>
    public Task OpenAsync(string directory, bool save = true) => OpenCoreAsync(directory, save, reuse: false);

    /// <summary>
    /// Reads an open collection again after INU changed one of its files, reading only the files
    /// that changed (decision 96), or opens it if it isn't open. The rows that read the same keep
    /// their place, selection, and focus.
    /// </summary>
    public Task ReadAgainAsync(string directory) => OpenCoreAsync(directory, save: false, reuse: true);

    private async Task OpenCoreAsync(string directory, bool save, bool reuse)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _opening++;
        _generation++;
        IsOpening = true;
        try
        {
            var files = _fileSystem;
            var previous = reuse ? _open.Find(c => SamePath(c.Directory, Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)))) : null;
            var result = await Task.Run(() => previous is null
                ? CollectionFormats.OpenAsync(directory, files, CancellationToken.None)
                : CollectionFormats.ReopenAsync(previous, files, CancellationToken.None)).ConfigureAwait(true);
            if (result.Collection is not { } collection)
            {
                Error = result.Error;
                return;
            }

            Error = null;
            var index = _open.FindIndex(c => SamePath(c.Directory, collection.Directory));
            if (index >= 0)
            {
                Replace(_open[index], collection);
            }
            else
            {
                _open.Add(collection);
                InsertRows(collection, Rows.Count);
            }

            if (save)
            {
                _saveOpen([.. _open.Select(c => c.Directory)]);
            }
        }
        finally
        {
            _generation++;
            if (--_opening == 0)
            {
                IsOpening = false;
            }

            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>
    /// Starts checking open collections for changes made outside INU, every
    /// <paramref name="interval"/> while the window is visible. Call once, on the UI thread.
    /// </summary>
    public void StartWatching(TimeSpan interval)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_watching is null)
        {
            _watching = Task.Run(() => WatchAsync(interval, _stopWatching.Token));
        }
    }

    /// <summary>
    /// Pauses checking while the window is minimised; resuming checks at once. Call on the UI thread.
    /// A check part way through when the window is minimised applies nothing, as with any other
    /// check something overtook; the one on restoring will find the same change.
    /// </summary>
    public void SetActive(bool active)
    {
        Dispatcher.UIThread.VerifyAccess();
        _active = active;
        if (active)
        {
            CheckSoon();
        }
        else
        {
            _generation++;
            _checkAgain = false;
        }
    }

    /// <summary>Checks now rather than at the next tick: the window came to the front, where an edit made elsewhere is most likely.</summary>
    public void CheckSoon()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // Already woken, or closing.
        }
    }

    /// <summary>
    /// Holds off checking while INU changes a collection's files itself, until the returned value
    /// is disposed, so INU's own change is never taken for someone else's. Dispose it on the UI thread.
    /// </summary>
    public IDisposable PauseWatching()
    {
        Dispatcher.UIThread.VerifyAccess();
        _paused++;
        _generation++;
        return new Resume(this);
    }

    private sealed class Resume(CollectionsViewModel owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner._paused--;
                owner._generation++;
            }
        }
    }

    /// <summary>
    /// Off the UI thread, lists each open collection's files and compares them with what was read
    /// (decision 96); a collection that changed is read again, taking unchanged requests from the
    /// last read, and swapped in on the UI thread, keeping the rows that read the same. Then the
    /// window hears of it, to bring its tabs up to date. A check that overlaps a read, a close, or a
    /// change INU is making applies nothing; the next one will.
    /// </summary>
    /// <remarks>
    /// A check asked for while one is running isn't dropped: that one may have listed the files
    /// just before they changed, so another runs as soon as it finishes, and the task returned
    /// completes after it (decision 111). Any number asked for meanwhile share that one.
    /// Minimising the window drops it, as it overtakes the running one.
    /// </remarks>
    public Task CheckForChangesAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_paused > 0 || _closed)
        {
            return Task.CompletedTask;
        }

        if (_check is { IsCompleted: false } running)
        {
            _checkAgain = true;
            return running;
        }

        _check = CheckUntilUpToDateAsync();
        return _check;
    }

    private async Task CheckUntilUpToDateAsync()
    {
        do
        {
            _checkAgain = false;
            await CheckOnceAsync().ConfigureAwait(true);
        }
        while (_checkAgain && _paused == 0 && !_closed);
    }

    private async Task CheckOnceAsync()
    {
        var closing = _stopWatching.Token;
        try
        {
            var files = _fileSystem;
            foreach (var collection in _open.ToList())
            {
                var generation = _generation;
                var (changed, seen) = await Task.Run(() => (CollectionFormats.HasChanged(collection, files, out var now), now)).ConfigureAwait(true);
                if (!changed || generation != _generation || !_open.Contains(collection))
                {
                    continue;
                }

                if (_failed.TryGetValue(collection, out var failed) && seen.SameAs(failed.Seen))
                {
                    // Still as it was when it couldn't be read; reading it again would only fail again.
                    continue;
                }

                var result = await Task.Run(() => CollectionFormats.ReopenAsync(collection, files, closing), closing).ConfigureAwait(true);
                if (generation != _generation || !_open.Contains(collection))
                {
                    continue;
                }

                if (result.Collection is not { } reread)
                {
                    var error = $"{collection.Name} changed outside INU and can't be read now. {result.Error} The sidebar shows it as it was last read; INU reads it again when it changes.";
                    _failed[collection] = (seen, error);
                    Error = error;
                    continue;
                }

                if (_failed.Remove(collection, out var cleared) && Error == cleared.Error)
                {
                    Error = null;
                }

                Replace(collection, reread);
                ChangesTakenIn++;
                if (_changedOutside is not null)
                {
                    await _changedOutside(collection, reread).ConfigureAwait(true);
                }
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested)
        {
            // The window is closing; what was being read no longer matters.
        }
    }

    private async Task WatchAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            bool woken;
            try
            {
                woken = await _wake.WaitAsync(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (woken || _active)
            {
                // Posted rather than awaited: the check runs on the UI thread and skips itself if
                // one is still going, so this loop never waits on the window. A tick posted just
                // before the window was minimised runs after it, so it asks again there.
                Dispatcher.UIThread.Post(() =>
                {
                    if (woken || _active)
                    {
                        _ = CheckForChangesAsync();
                    }
                });
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        await _stopWatching.CancelAsync().ConfigureAwait(false);
        if (_watching is not null)
        {
            await _watching.ConfigureAwait(false);
        }

        _stopWatching.Dispose();
        _wake.Dispose();
    }

    /// <summary>
    /// Swaps a new read of an open collection in for the old one. Every row that reads the same as
    /// before, in the same order, is kept and pointed at the new read, so the selection, the
    /// keyboard focus, and the scroll position stay where they are; only the runs of rows between
    /// them are replaced, each in one change (decision 96).
    /// </summary>
    private void Replace(CollectionTree old, CollectionTree collection)
    {
        _open[_open.IndexOf(old)] = collection;
        _failed.Remove(old);
        _generation++;
        var start = -1;
        var end = 0;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i].Collection, old))
            {
                start = start < 0 ? i : start;
                end = i + 1;
            }
        }

        if (start < 0)
        {
            InsertRows(collection, Rows.Count);
            return;
        }

        var root = new CollectionRowViewModel(collection, collection.Root, CollectionRowKind.Collection, 0) { IsExpanded = Rows[start].IsExpanded };
        List<CollectionRowViewModel> fresh = root.IsExpanded ? [root, .. ChildRows(root)] : [root];

        // Rows are one per path, so an unchanged row is found by its path. Taking them in order,
        // each later in the new rows than the last, keeps every row that didn't change or move.
        var freshIndex = new Dictionary<(CollectionRowKind, string), int>(fresh.Count);
        for (var i = 0; i < fresh.Count; i++)
        {
            freshIndex.TryAdd((fresh[i].Kind, fresh[i].Item.Path), i);
        }

        var kept = new List<(int Old, int Fresh)> { (-1, -1) };
        for (var i = start; i < end; i++)
        {
            if (freshIndex.TryGetValue((Rows[i].Kind, Rows[i].Item.Path), out var at) && at > kept[^1].Fresh && Rows[i].LooksLike(fresh[at]))
            {
                kept.Add((i - start, at));
            }
        }

        kept.Add((end - start, fresh.Count));
        var selected = SelectedRow is { } row && ReferenceEquals(row.Collection, old) ? (row.Kind, row.Item.Path) : default((CollectionRowKind, string)?);

        // From the last run back, so the indices of the runs before stay as they were.
        for (var k = kept.Count - 1; k >= 1; k--)
        {
            var (oldFrom, freshFrom) = (kept[k - 1].Old + 1, kept[k - 1].Fresh + 1);
            var (oldTo, freshTo) = kept[k];
            if (oldTo < end - start)
            {
                Rows[start + oldTo].Retarget(fresh[freshTo]);
            }

            Rows.ReplaceRange(start + oldFrom, oldTo - oldFrom, fresh.GetRange(freshFrom, freshTo - freshFrom));
        }

        // The selection, if its row was replaced, moves to the row of the same item.
        if (selected is { } key && (SelectedRow is null || !ReferenceEquals(SelectedRow.Collection, collection)))
        {
            SelectedRow = Rows.Skip(start).Take(fresh.Count).FirstOrDefault(r => r.Kind == key.Item1 && string.Equals(r.Item.Path, key.Item2, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Opens the collections that were open last time, in order. One that can't be opened any more
    /// (moved, deleted, or broken) is left out and says why.
    /// </summary>
    public async Task RestoreAsync(IReadOnlyList<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var errors = new List<string>();
        foreach (var directory in directories)
        {
            await OpenAsync(directory, save: false).ConfigureAwait(true);
            if (Error is { } error)
            {
                errors.Add(error);
            }
        }

        Error = errors.Count == 0 ? null : string.Join("\n", errors);
        _saveOpen([.. _open.Select(c => c.Directory)]);
    }

    /// <summary>Closes the collection <paramref name="row"/> (or the selected row) is in.</summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close(CollectionRowViewModel? row)
    {
        row ??= SelectedRow;
        if (row is null)
        {
            return;
        }

        var collection = row.Collection;
        if (!_open.Remove(collection))
        {
            return;
        }

        _generation++;
        _failed.Remove(collection);

        RemoveRows(collection);
        _saveOpen([.. _open.Select(c => c.Directory)]);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool CanClose(CollectionRowViewModel? row) => row is not null || SelectedRow is not null;

    /// <summary>
    /// Selects the row of the request or folder at <paramref name="path"/> in an open collection,
    /// expanding the collection and every folder above it so the row is in view. False when no open
    /// collection has it (read the collection again first if the file is new).
    /// </summary>
    public bool Reveal(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var collection in _open)
        {
            if (Find(collection.Root, path) is not { } item)
            {
                continue;
            }

            var above = new List<CollectionFolder>();
            for (var folder = item.Parent; folder is not null; folder = folder.Parent)
            {
                above.Insert(0, folder);
            }

            foreach (var folder in above)
            {
                var row = Rows.FirstOrDefault(r => ReferenceEquals(r.Collection, collection) && ReferenceEquals(r.Folder, folder));
                if (row is null)
                {
                    return false;
                }

                SetExpanded(row, true);
            }

            SelectedRow = Rows.FirstOrDefault(r => ReferenceEquals(r.Item, item) && r.Kind != CollectionRowKind.Collection);
            return SelectedRow is not null;
        }

        return false;

        static CollectionItem? Find(CollectionFolder folder, string path)
        {
            foreach (var item in folder.Items)
            {
                if (SamePath(item.Path, path))
                {
                    return item;
                }

                if (item is CollectionFolder child && Find(child, path) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    /// <summary>Expands a collapsed folder or collapses an expanded one.</summary>
    [RelayCommand]
    public void Toggle(CollectionRowViewModel? row)
    {
        if (row is not { IsExpandable: true })
        {
            return;
        }

        SetExpanded(row, !row.IsExpanded);
    }

    /// <summary>Right arrow: expand. Left arrow: collapse, or go up to the folder above.</summary>
    public void SetExpanded(CollectionRowViewModel row, bool expanded)
    {
        ArgumentNullException.ThrowIfNull(row);
        var index = Rows.IndexOf(row);
        if (index < 0)
        {
            return;
        }

        if (!row.IsExpandable || row.IsExpanded == expanded)
        {
            if (!expanded && (!row.IsExpandable || !row.IsExpanded))
            {
                // Collapse on a leaf, or a collapsed folder, moves to its parent row.
                for (var i = index - 1; i >= 0; i--)
                {
                    if (Rows[i].Depth < row.Depth)
                    {
                        SelectedRow = Rows[i];
                        break;
                    }
                }
            }

            return;
        }

        row.IsExpanded = expanded;
        if (row.Kind == CollectionRowKind.Folder)
        {
            if (expanded)
            {
                _expanded.Add(row.Item.Path);
            }
            else
            {
                _expanded.Remove(row.Item.Path);
            }
        }

        if (expanded)
        {
            Rows.ReplaceRange(index + 1, 0, ChildRows(row));
        }
        else
        {
            var end = index + 1;
            while (end < Rows.Count && Rows[end].Depth > row.Depth)
            {
                end++;
            }

            Rows.ReplaceRange(index + 1, end - index - 1, []);
        }
    }

    private void InsertRows(CollectionTree collection, int at)
    {
        var root = new CollectionRowViewModel(collection, collection.Root, CollectionRowKind.Collection, 0) { IsExpanded = true };
        Rows.ReplaceRange(at, 0, [root, .. ChildRows(root)]);
    }

    private void RemoveRows(CollectionTree collection)
    {
        var start = -1;
        var end = 0;
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i].Collection, collection))
            {
                start = start < 0 ? i : start;
                end = i + 1;
            }
        }

        if (start >= 0)
        {
            if (SelectedRow is { } selected && ReferenceEquals(selected.Collection, collection))
            {
                SelectedRow = null;
            }

            Rows.ReplaceRange(start, end - start, []);
        }
    }

    /// <summary>The rows under <paramref name="row"/>, with any folders already expanded beneath it.</summary>
    private List<CollectionRowViewModel> ChildRows(CollectionRowViewModel row)
    {
        var rows = new List<CollectionRowViewModel>();
        AddChildRows(row, rows);
        return rows;
    }

    private void AddChildRows(CollectionRowViewModel row, List<CollectionRowViewModel> rows)
    {
        if (row.Folder is not { } folder)
        {
            return;
        }

        foreach (var item in folder.Items)
        {
            var kind = item switch
            {
                CollectionFolder => CollectionRowKind.Folder,
                CollectionRequest => CollectionRowKind.Request,
                _ => CollectionRowKind.Broken,
            };
            var child = new CollectionRowViewModel(row.Collection, item, kind, row.Depth + 1)
            {
                IsExpanded = kind == CollectionRowKind.Folder && _expanded.Contains(item.Path),
            };
            rows.Add(child);
            if (child.IsExpanded)
            {
                AddChildRows(child, rows);
            }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>
/// The visible rows. Expanding a folder of thousands of requests is one change, not one per row
/// (decision 85): a single ranged add or remove, which Avalonia's lists take in one go, and which
/// leaves the other rows, and the one with the keyboard focus, where they are.
/// </summary>
public sealed class RowList : ObservableCollection<CollectionRowViewModel>
{
    /// <summary>Replaces <paramref name="removeCount"/> rows at <paramref name="index"/> with <paramref name="rows"/>.</summary>
    public void ReplaceRange(int index, int removeCount, IReadOnlyList<CollectionRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (removeCount == 0 && rows.Count == 0)
        {
            return;
        }

        CheckReentrancy();
        var list = (List<CollectionRowViewModel>)Items;
        if (removeCount > 0)
        {
            var removed = list.GetRange(index, removeCount);
            list.RemoveRange(index, removeCount);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        }

        if (rows.Count > 0)
        {
            list.InsertRange(index, rows);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, rows.ToList(), index));
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
    }
}
