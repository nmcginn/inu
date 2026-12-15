using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Inu.Core.GraphQL;
using Inu.Core.History;
using Inu.Core.Http;

namespace Inu.App.ViewModels;

/// <summary>One line of the history sidebar. Every string is worked out off the UI thread.</summary>
public sealed record HistoryItemViewModel(
    string Id,
    string Method,
    string Url,
    string StatusText,
    StatusKind Kind,
    string WhenText,
    string SourceText,
    string ToolTip)
{
    /// <summary>Its request body is a GraphQL request body (M31), so the entry opens in the query editor.</summary>
    public bool IsGraphQL { get; init; }

    /// <summary>A GraphQL entry's operation, as <c>query GetUser</c>, when it has a name.</summary>
    public string? Operation { get; init; }

    /// <summary>The method, or GQL for a GraphQL entry, as the collections sidebar marks a GraphQL request.</summary>
    public string Badge => IsGraphQL ? "GQL" : Method;

    /// <summary>What the row is called: a GraphQL entry's operation where it has one, otherwise its URL.</summary>
    public string Label => Operation ?? Url;
}

/// <summary>What the sidebar knows of a request body: GraphQL, with its operation's name if it has one.</summary>
internal sealed record GraphQLMark(string? Operation);

/// <summary>
/// The history sidebar, fed by the shared store (PLAN §4.4). About once a second while the window
/// is visible it asks the store whether anything changed (<c>PRAGMA data_version</c>, decision 11),
/// and only then reloads the list, so a request sent from the CLI shows up within about a second.
/// Every query runs on the thread pool; the UI thread only swaps in the finished list.
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>The most recent entries the sidebar lists (decision 60). Search arrives later.</summary>
    public const int ListedEntries = 1_000;

    private readonly HistoryStore? _store;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private HistoryWatcher? _watcher;
    private Task? _loop;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile bool _active = true;

    /// <summary>
    /// Each listed request body's mark, by the hash history keeps it under (M31): <c>null</c> for a
    /// body that isn't GraphQL. A body is read and told once, so a reload reads only the new ones.
    /// Touched only by the poll, under its gate.
    /// </summary>
    private readonly Dictionary<string, GraphQLMark?> _marks = new(StringComparer.Ordinal);

    /// <param name="store">The store, or <c>null</c> when INU has nowhere to keep history.</param>
    /// <param name="unavailable">Why there is no store, shown in place of the list.</param>
    public HistoryViewModel(HistoryStore? store, string? unavailable, TimeProvider time, TimeSpan interval)
    {
        _store = store;
        _time = time;
        _interval = interval;
        Error = store is null ? unavailable ?? "History is unavailable." : null;
    }

    /// <summary>Newest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial IReadOnlyList<HistoryItemViewModel> Items { get; private set; } = [];

    [ObservableProperty]
    public partial HistoryItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(IsEmpty))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>True once a load found nothing, so the hint doesn't flash up before the first load.</summary>
    public bool IsEmpty => Reloads > 0 && Items.Count == 0 && Error is null;

    /// <summary>How many times the list has been replaced. Tests wait on it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int Reloads { get; private set; }

    /// <summary>Starts polling. Call once, on the UI thread.</summary>
    public void Start()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_store is null || _loop is not null)
        {
            return;
        }

        _watcher = _store.Watch();
        _loop = Task.Run(() => LoopAsync(_stop.Token));
    }

    /// <summary>Pauses polling while the window is minimised (PLAN §4.4: "while it's visible"); resuming checks at once.</summary>
    public void SetActive(bool active)
    {
        _active = active;
        if (active)
        {
            PollNow();
        }
    }

    /// <summary>Checks for changes now instead of at the next tick, as after INU's own send.</summary>
    public void PollNow()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // Already woken (one poll covers both), or closing.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        await _pollGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_watcher is not null)
            {
                await _watcher.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _pollGate.Release();
        }

        _stop.Dispose();
        _wake.Dispose();
        _pollGate.Dispose();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        var woken = true;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (woken || _active)
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                // Sleeps for the interval, or until PollNow, so INU's own sends appear at once
                // without polling the database any faster.
                woken = await _wake.WaitAsync(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        await _pollGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var poll = await _watcher!.PollAsync(cancellationToken).ConfigureAwait(false);
            if (!poll.Succeeded)
            {
                Post(items: null, poll.Error);
                return;
            }

            if (!poll.Changed)
            {
                return;
            }

            var listed = await _store!.ListAsync(new HistoryFilter { Limit = ListedEntries, WithRequestBody = true }, cancellationToken).ConfigureAwait(false);
            if (!listed.Succeeded)
            {
                Post(items: null, listed.Error);
                return;
            }

            await MarkAsync(listed.Entries, cancellationToken).ConfigureAwait(false);

            var now = _time.GetUtcNow();
            var zone = _time.LocalTimeZone;
            var items = new HistoryItemViewModel[listed.Entries.Count];
            for (var i = 0; i < items.Length; i++)
            {
                // ListAsync returns oldest first; the sidebar shows newest first.
                var entry = listed.Entries[listed.Entries.Count - 1 - i];
                items[i] = Item(entry, now, zone, entry.RequestBody is { } body ? _marks.GetValueOrDefault(body.Hash) : null);
            }

            Post(items, error: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing.
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void Post(IReadOnlyList<HistoryItemViewModel>? items, string? error) =>
        Dispatcher.UIThread.Post(() =>
        {
            Error = error is null ? null : $"History: {error}";
            if (items is null)
            {
                return;
            }

            // Swapping the whole list is one change notification, and the virtualising list only
            // builds the rows on screen, so the UI thread's cost doesn't grow with the history.
            var selected = SelectedItem?.Id;
            Items = items;
            SelectedItem = selected is null ? null : items.FirstOrDefault(i => i.Id == selected);
            Reloads++;
        });

    /// <summary>
    /// Tells the listed request bodies not yet told, as a tab opened from them will (M31): a body
    /// the query editor could hold (up to its 2 MB), kept whole, that is a GraphQL request body.
    /// Bodies are read in one go, those in the database only when their start could be GraphQL, so
    /// a list of large JSON bodies costs a few hundred bytes each. Off the UI thread, with the poll.
    /// </summary>
    private async Task MarkAsync(IReadOnlyList<HistorySummary> entries, CancellationToken cancellationToken)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (var entry in entries)
        {
            if (entry.RequestBody is not { } body || !listed.Add(body.Hash) || _marks.ContainsKey(body.Hash))
            {
                continue;
            }

            if (body.Truncated || body.OriginalSizeBytes > RequestTabViewModel.EditableBodyLimitBytes)
            {
                _marks[body.Hash] = null;
            }
            else
            {
                unknown.Add(body.Hash);
            }
        }

        // Only what's listed is kept, so the marks never outgrow the list.
        foreach (var hash in _marks.Keys.Where(h => !listed.Contains(h)).ToList())
        {
            _marks.Remove(hash);
        }

        if (unknown.Count == 0)
        {
            return;
        }

        var read = await _store!.ReadBodiesAsync(unknown, RequestTabViewModel.EditableBodyLimitBytes, GraphQLRequestBody.PrefixBytes, GraphQLRequestBody.MightBe, cancellationToken).ConfigureAwait(false);
        if (!read.Succeeded)
        {
            // Unmarked this time, and asked again on the next reload; the list itself still shows.
            return;
        }

        foreach (var hash in unknown)
        {
            _marks[hash] = read.Bodies.TryGetValue(hash, out var bytes) && GraphQLRequestBody.Read(bytes) is { } parts
                ? new GraphQLMark(GraphQLRequestBody.OperationLabel(parts))
                : null;
        }
    }

    internal static HistoryItemViewModel Item(HistorySummary entry, DateTimeOffset now, TimeZoneInfo zone, GraphQLMark? graphQL = null)
    {
        var local = TimeZoneInfo.ConvertTime(entry.StartedAt, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var when = local.Date == today
            ? local.ToString("HH:mm:ss", CultureInfo.CurrentCulture)
            : local.ToString(local.Year == today.Year ? "MMM d HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        var (status, kind) = entry.StatusCode is { } code
            ? (code.ToString(CultureInfo.InvariantCulture), StatusKinds.Of(code))
            : (ResponseSnapshot.OutcomeText(entry.Outcome), StatusKind.Failed);
        if (entry.StatusCode is not null && entry.Outcome != SendOutcome.Completed)
        {
            kind = StatusKind.Failed;
        }

        var source = entry.Source == HistorySource.Cli ? "CLI" : "GUI";
        var tip = $"{entry.Method} {entry.Url}\n{status} · {ResponseViewModel.FormatDuration(entry.Total)} · {local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)} · from the {source} · {entry.Id}";
        if (graphQL is not null)
        {
            tip = (graphQL.Operation is { } operation ? $"GraphQL {operation}\n" : "GraphQL\n") + tip;
        }

        return new HistoryItemViewModel(entry.Id, entry.Method, entry.Url, status, kind, when, source, tip)
        {
            IsGraphQL = graphQL is not null,
            Operation = graphQL?.Operation,
        };
    }
}
