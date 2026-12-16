using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inu.App.ViewModels;

namespace Inu.App.Views;

public sealed partial class RequestTabView : UserControl
{
    public RequestTabView()
    {
        InitializeComponent();
        EditorSetup.Configure(BodyEditor);
        EditorSetup.Configure(GraphQLQueryEditor);
        EditorSetup.Configure(GraphQLVariablesEditor);
        // Before AvaloniaEdit's own paste handler, which would lay the pasted text out in full when
        // it moves the caret to its end, before anything could take it back out (decision 68).
        BodyEditor.TextArea.AddHandler(KeyDownEvent, OnBodyKeyDown, RoutingStrategies.Tunnel);
        // Drops only bubble, and AvaloniaEdit handles them on the text area, so this listens on the
        // text view inside it, which the drop passes first.
        BodyEditor.TextArea.TextView.AddHandler(DragDrop.DropEvent, OnBodyDrop, RoutingStrategies.Bubble);
        DataContextChanged += (_, _) => FollowTab();
        AttachedToVisualTree += (_, _) => ShowQueryIfAsked();

        // M32: F1 and Ctrl+click (Cmd+click) open the docs at the name in the query; tunnelling, so
        // AvaloniaEdit's own click handling never starts a selection for them.
        GraphQLQueryEditor.TextArea.AddHandler(KeyDownEvent, OnQueryKeyDown, RoutingStrategies.Tunnel);
        GraphQLQueryEditor.TextArea.AddHandler(PointerPressedEvent, OnQueryPointerPressed, RoutingStrategies.Tunnel);
        GraphQLArea.AddHandler(KeyDownEvent, OnDocsHistoryKey, RoutingStrategies.Tunnel);
        GraphQLArea.ColumnDefinitions[0].MinWidth = 200;
        DocsPane.Dismissed += (_, _) => GraphQLQueryEditor.TextArea.Focus();
        PaneSplitter.DragCompleted += (_, _) => _panesResized = true;
        ResourcesChanged += (_, _) => SizePanes();
    }

    /// <summary>The request's and the response's shares of the tab, as star weights.</summary>
    internal const double RequestShare = 2, ResponseShare = 3, GraphQLRequestShare = 3, GraphQLResponseShare = 2;


    /// <summary>Set once the splitter between the request and the response is dragged: from then on, the tab keeps the person's split.</summary>
    private bool _panesResized;

    /// <summary>
    /// The response gets three fifths of the tab, since a request's few header rows left half of
    /// it empty while a response scrolled (M36); a GraphQL request gets three fifths instead, for
    /// its query and variables editors. Followed as the body changes kind, until the splitter is
    /// dragged.
    /// </summary>
    private void SizePanes()
    {
        var graphQL = _followed?.ShowsGraphQLBody == true;

        // What a GraphQL request's Body needs for its schema line, both editors at two lines, and a
        // problem; in a short window the response gives way to it, since it scrolls. By density.
        TabGrid.RowDefinitions[2].MinHeight = graphQL && this.TryFindResource("InuGraphQLRequestMinHeight", out var least) && least is double height ? height : 0;
        if (_panesResized)
        {
            return;
        }

        TabGrid.RowDefinitions[2].Height = new GridLength(graphQL ? GraphQLRequestShare : RequestShare, GridUnitType.Star);
        TabGrid.RowDefinitions[4].Height = new GridLength(graphQL ? GraphQLResponseShare : ResponseShare, GridUnitType.Star);
    }

    /// <summary>The docs pane's width while it's open: its first, and then as its splitter last left it.</summary>
    private double _docsWidth = 340;

    private GraphQLDocsViewModel? _docs;

    /// <summary>Follows the tab's docs pane: open, it takes its column and the Body section is shown; hidden, its column goes.</summary>
    private void FollowDocs(RequestTabViewModel? tab)
    {
        if (_docs is not null)
        {
            _docs.PropertyChanged -= OnDocsPropertyChanged;
        }

        _docs = tab?.Docs;
        if (_docs is not null)
        {
            _docs.PropertyChanged += OnDocsPropertyChanged;
        }

        SizeDocs();
    }

    private void OnDocsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GraphQLDocsViewModel.IsOpen))
        {
            SizeDocs();
            if (_docs?.IsOpen == true)
            {
                BodyTab.IsSelected = true;
            }
        }
    }

    private void SizeDocs()
    {
        var column = GraphQLArea.ColumnDefinitions[2];
        if (_docs?.IsOpen == true)
        {
            column.MinWidth = 200;
            column.Width = new GridLength(_docsWidth);
        }
        else
        {
            if (column.ActualWidth >= 200)
            {
                _docsWidth = column.ActualWidth;
            }

            column.MinWidth = 0;
            column.Width = new GridLength(0);
        }
    }

    /// <summary>
    /// Ctrl+Shift+D (Cmd+Shift+D): shows the docs pane with the keyboard in its search, or hides it
    /// with the keyboard back in the query. Only a GraphQL body has one.
    /// </summary>
    internal void ToggleDocs()
    {
        if (DataContext is not RequestTabViewModel { ShowsGraphQLBody: true } tab)
        {
            return;
        }

        tab.Docs.IsOpen = !tab.Docs.IsOpen;
        if (tab.Docs.IsOpen)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(DocsPane.FocusSearch, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else
        {
            GraphQLQueryEditor.TextArea.Focus();
        }
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1 && e.KeyModifiers == KeyModifiers.None && DataContext is RequestTabViewModel tab)
        {
            e.Handled = true;
            UiWork.Start(() => tab.ShowDocsAtAsync(GraphQLQueryEditor.CaretOffset));
        }
    }

    private void OnQueryPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var command = this.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.KeyModifiers != command || !e.GetCurrentPoint(GraphQLQueryEditor.TextArea).Properties.IsLeftButtonPressed || DataContext is not RequestTabViewModel tab)
        {
            return;
        }

        if (GraphQLQueryEditor.GetPositionFromPoint(e.GetPosition(GraphQLQueryEditor)) is { } position)
        {
            e.Handled = true;
            var offset = GraphQLQueryEditor.Document.GetOffset(position.Location);
            UiWork.Start(() => tab.ShowDocsAtAsync(offset));
        }
    }

    /// <summary>
    /// Back and Forward in the docs, from the query or the pane: Alt+Left and Alt+Right, and
    /// Cmd+[ and Cmd+] on macOS, as a browser has them.
    /// </summary>
    private void OnDocsHistoryKey(object? sender, KeyEventArgs e)
    {
        if (_docs is not { IsOpen: true } docs)
        {
            return;
        }

        var command = this.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        var back = (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt) || (command == KeyModifiers.Meta && e.Key == Key.OemOpenBrackets && e.KeyModifiers == KeyModifiers.Meta);
        var forward = (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.Alt) || (command == KeyModifiers.Meta && e.Key == Key.OemCloseBrackets && e.KeyModifiers == KeyModifiers.Meta);
        if (back)
        {
            docs.BackCommand.Execute(null);
            e.Handled = true;
        }
        else if (forward)
        {
            docs.ForwardCommand.Execute(null);
            e.Handled = true;
        }
    }

    private RequestTabViewModel? _followed;

    /// <summary>Listens to the tab this view shows, for <see cref="RequestTabViewModel.StartsInQuery"/>.</summary>
    private void FollowTab()
    {
        if (_followed is not null)
        {
            _followed.PropertyChanged -= OnTabPropertyChanged;
        }

        _followed = DataContext as RequestTabViewModel;
        if (_followed is not null)
        {
            _followed.PropertyChanged += OnTabPropertyChanged;
        }

        FollowDocs(_followed);
        SizePanes();

        ShowQueryIfAsked();
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RequestTabViewModel.ShowsGraphQLBody))
        {
            SizePanes();
        }

        if (e.PropertyName is nameof(RequestTabViewModel.StartsInQuery) or nameof(RequestTabViewModel.IsSelected))
        {
            ShowQueryIfAsked();
        }
    }

    /// <summary>
    /// A new GraphQL request's tab, on screen: its Body section, where the query editor is, with the
    /// caret in the editor once it's laid out.
    /// </summary>
    private void ShowQueryIfAsked()
    {
        if (_followed is not { StartsInQuery: true, IsSelected: true, ShowsGraphQLBody: true } tab || TopLevel.GetTopLevel(this) is null)
        {
            return;
        }

        tab.StartsInQuery = false;
        BodyTab.IsSelected = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => GraphQLQueryEditor.TextArea.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The environment list drops down: an environment file added or removed since is listed, or not.</summary>
    private void OnEnvironmentsOpened(object? sender, EventArgs e)
    {
        if (DataContext is RequestTabViewModel tab)
        {
            UiWork.Start(tab.RefreshEnvironmentsAsync);
        }
    }

    /// <summary>A problem in the list below the query: the caret goes to it.</summary>
    private void OnQueryProblemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Inu.Core.GraphQL.GraphQLDiagnostic problem })
        {
            GraphQLEditor.GoTo(GraphQLQueryEditor, problem);
        }
    }

    /// <summary>Text dropped on the body editor goes the same way as a paste.</summary>
    private void OnBodyDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not RequestTabViewModel tab || e.DataTransfer.TryGetText() is not { Length: > 0 } text)
        {
            return;
        }

        var position = BodyEditor.GetPositionFromPoint(e.GetPosition(BodyEditor));
        var offset = position is { } at ? BodyEditor.Document.GetOffset(at.Location) : BodyEditor.Document.TextLength;
        if (tab.KeepIfTooLargeToEdit(text, offset, 0))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Pastes through the view-model, which keeps text too large to edit out of the editor; anything
    /// else is pasted as AvaloniaEdit would paste it.
    /// </summary>
    private void OnBodyKeyDown(object? sender, KeyEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        var gestures = this.GetPlatformSettings()?.HotkeyConfiguration.Paste;
        if (DataContext is not RequestTabViewModel tab || top?.Clipboard is not { } clipboard || gestures is null || !gestures.Any(g => g.Matches(e)))
        {
            return;
        }

        // Before the clipboard is read, so AvaloniaEdit's own paste never sees the key.
        e.Handled = true;
        UiWork.Start(() => PasteAsync(tab, clipboard));
    }

    private async Task PasteAsync(RequestTabViewModel tab, IClipboard clipboard)
    {
        var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var selection = BodyEditor.TextArea.Selection.SurroundingSegment;
        var offset = selection?.Offset ?? BodyEditor.CaretOffset;
        if (!tab.KeepIfTooLargeToEdit(text, offset, selection?.Length ?? 0))
        {
            BodyEditor.TextArea.Selection.ReplaceSelectionWithText(text);
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ShowHeaderRows();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (IsLoaded)
        {
            ShowHeaderRows();
        }
    }

    /// <summary>
    /// The header rows are handed to their virtualising list only once the view has been laid out.
    /// On its first layout the list doesn't yet know how tall its viewport is and builds every row:
    /// about 100 ms for a request with 20 headers. After it, it builds only the rows in view.
    /// </summary>
    private void ShowHeaderRows() => HeaderRows.ItemsSource = (DataContext as RequestTabViewModel)?.Headers;
}
