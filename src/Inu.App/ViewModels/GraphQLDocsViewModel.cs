using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.GraphQL;

namespace Inu.App.ViewModels;

/// <summary>
/// A GraphQL tab's schema documentation pane (M32, PLAN §4.8): the fetched schema's pages, Back and
/// Forward between them, and a search over type and field names. Each page and each search is built
/// off the UI thread as rows (<see cref="GraphQLDocs"/>), which a virtualised list draws; a build
/// overtaken by another is dropped unseen.
/// </summary>
public sealed partial class GraphQLDocsViewModel(IWebBrowser? browser) : ObservableObject
{
    /// <summary>How many places Back remembers; older ones are dropped.</summary>
    internal const int HistoryLimit = 100;

    /// <summary>A place, with the search that was typed there: Back returns to a search's results too.</summary>
    private sealed record Entry(GraphQLDocsLocation Location, string Search);

    private readonly List<Entry> _back = [];
    private readonly List<Entry> _forward = [];
    private int _builds;

    /// <summary>Whether the pane is shown beside the query.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>The schema it documents; <c>null</c> until one is fetched, and the pane says so.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSchema), nameof(HasNoSchema))]
    public partial GraphQLSchema? Schema { get; set; }

    public bool HasSchema => Schema is not null;

    public bool HasNoSchema => Schema is null;

    /// <summary>The page shown, and the row on it picked out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial GraphQLDocsLocation Location { get; private set; } = GraphQLDocsLocation.Schema;

    /// <summary>The page's rows, or the search's.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<GraphQLDocsRow> Rows { get; private set; } = [];

    /// <summary>The row the location picks out, brought into view and selected; -1 for the top.</summary>
    [ObservableProperty]
    public partial int FocusIndex { get; private set; } = -1;

    /// <summary>Type and field names to find, as typed; empty to show the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(Title))]
    public partial string SearchText { get; set; } = "";

    public bool IsSearching => SearchText.Trim().Length > 0;

    /// <summary>What the pane shows, as its header says.</summary>
    public string Title => IsSearching ? "Search" : Location.Page.ToString();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    public partial bool CanGoBack { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForwardCommand))]
    public partial bool CanGoForward { get; private set; }

    /// <summary>Where Back goes, for its tooltip.</summary>
    public string BackHint => _back.Count > 0 ? $"Back to {Describe(_back[^1])}" : "Back";

    public string ForwardHint => _forward.Count > 0 ? $"Forward to {Describe(_forward[^1])}" : "Forward";

    private static string Describe(Entry entry) => entry.Search.Trim().Length > 0 ? $"the search for “{entry.Search.Trim()}”" : entry.Location.Page.ToString();

    /// <summary>Why F1 opened the pane where it was: nothing documented under the caret. Cleared on the next move.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    public partial string? Note { get; set; }

    public bool HasNote => Note is not null;

    /// <summary>A page or search was built and its rows shown: the view brings <see cref="FocusIndex"/> into view.</summary>
    public event EventHandler? RowsShown;

    /// <summary>Whether a page or search is still being built.</summary>
    [ObservableProperty]
    public partial bool IsBuilding { get; private set; }

    partial void OnSchemaChanged(GraphQLSchema? value) => Build();

    partial void OnSearchTextChanged(string value)
    {
        Note = null;
        Build();
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (value && Rows.Count == 0)
        {
            Build();
        }
    }

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand]
    private void Close() => IsOpen = false;

    /// <summary>Opens the pane at <paramref name="location"/>: F1 or Ctrl+click on a name in the query.</summary>
    public void ShowAt(GraphQLDocsLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        IsOpen = true;
        GoTo(location);
    }

    /// <summary>Goes to <paramref name="location"/>, leaving where the pane was for Back.</summary>
    [RelayCommand]
    public void GoTo(GraphQLDocsLocation? location)
    {
        if (location is null)
        {
            return;
        }

        var here = new Entry(Location, SearchText);
        if (here != new Entry(location, ""))
        {
            Push(_back, here);
            _forward.Clear();
        }

        Show(new Entry(location, ""));
    }

    /// <summary>Back to the schema's own page.</summary>
    [RelayCommand]
    private void Home() => GoTo(GraphQLDocsLocation.Schema);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        if (_back.Count == 0)
        {
            return;
        }

        var to = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        Push(_forward, new Entry(Location, SearchText));
        Show(to);
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void Forward()
    {
        if (_forward.Count == 0)
        {
            return;
        }

        var to = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        Push(_back, new Entry(Location, SearchText));
        Show(to);
    }

    /// <summary>A row's own place, as Enter on it goes there.</summary>
    [RelayCommand]
    private void Follow(GraphQLDocsRow? row) => GoTo(row?.Target);

    /// <summary>A web link in a description, clicked: opened in the system browser, and only if it's an http or https address.</summary>
    public Task OpenLinkAsync(string? url) =>
        browser is not null && GraphQLMarkdown.WebAddress(url) ? browser.OpenAsync(new Uri(url!, UriKind.Absolute)) : Task.CompletedTask;

    private static void Push(List<Entry> stack, Entry entry)
    {
        stack.Add(entry);
        if (stack.Count > HistoryLimit)
        {
            stack.RemoveAt(0);
        }
    }

    private void Show(Entry entry)
    {
        Note = null;
        Location = entry.Location;
        CanGoBack = _back.Count > 0;
        CanGoForward = _forward.Count > 0;
        OnPropertyChanged(nameof(BackHint));
        OnPropertyChanged(nameof(ForwardHint));
        if (SearchText != entry.Search)
        {
            // Builds, through OnSearchTextChanged.
            SearchText = entry.Search;
        }
        else
        {
            Build();
        }
    }

    /// <summary>
    /// Builds the page or the search off the UI thread. Nothing is built while the pane is closed;
    /// opening it builds what it shows.
    /// </summary>
    private void Build()
    {
        var build = ++_builds;
        if (!IsOpen || Schema is not { } schema)
        {
            Rows = [];
            FocusIndex = -1;
            IsBuilding = false;
            return;
        }

        var location = Location;
        var search = SearchText;
        IsBuilding = true;
        UiWork.Start(async () =>
        {
            var (rows, focus) = await Task.Run(
                () =>
                {
                    if (search.Trim().Length > 0)
                    {
                        return (GraphQLDocs.Search(schema, search).Rows, -1);
                    }

                    var page = GraphQLDocs.Page(schema, location);
                    return (page, GraphQLDocs.Focus(page, location));
                },
                CancellationToken.None).ConfigureAwait(true);
            if (build != _builds)
            {
                return;
            }

            Rows = rows;
            FocusIndex = focus;
            IsBuilding = false;
            RowsShown?.Invoke(this, EventArgs.Empty);
        });
    }
}
