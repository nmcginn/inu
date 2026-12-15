using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.Core.GraphQL;

namespace Inu.App.Views;

/// <summary>
/// The schema documentation pane (M32). Its rows go to the page they name when a link in them is
/// clicked, or when Enter is pressed on one; the mouse's back and forward buttons go Back and
/// Forward; Escape clears a search, then hides the pane.
/// </summary>
public sealed partial class GraphQLDocsView : UserControl
{
    public const string HideHint = "Hide the docs (Ctrl+Shift+D, or Cmd+Shift+D on macOS)";

    private GraphQLDocsViewModel? _docs;

    public GraphQLDocsView()
    {
        InitializeComponent();
        DocsList.AddHandler(GraphQLDocsRowView.LinkClickedEvent, OnLinkClicked);
        DocsList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Hidden by Escape: the query editor takes the keyboard back.</summary>
    internal event EventHandler? Dismissed;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_docs is not null)
        {
            _docs.RowsShown -= OnRowsShown;
        }

        _docs = (DataContext as RequestTabViewModel)?.Docs;
        if (_docs is not null)
        {
            _docs.RowsShown += OnRowsShown;
        }
    }

    /// <summary>A page was built: its picked-out row is selected and brought into view, or the list goes back to its top.</summary>
    private void OnRowsShown(object? sender, EventArgs e)
    {
        if (_docs is not { } docs || docs.Rows.Count == 0)
        {
            return;
        }

        // A page built while the keyboard was in the list (Enter on a row, a link clicked) replaces
        // the row that had it; the keyboard stays in the list, on the row picked out or the first.
        var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var keepKeyboard = DocsList.IsKeyboardFocusWithin || focus is null || (focus is Visual visual && !visual.IsAttachedToVisualTree());
        var index = docs.FocusIndex;
        DocsList.SelectedIndex = index;
        DocsList.ScrollIntoView(Math.Max(index, 0));
        if (index > 0)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => NearTop(index), Avalonia.Threading.DispatcherPriority.Loaded);
        }

        if (keepKeyboard && IsEffectivelyVisible)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => (DocsList.ContainerFromIndex(Math.Max(DocsList.SelectedIndex, 0)) as Control ?? DocsList).Focus(NavigationMethod.Directional),
                Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// A picked-out row is put near the top of the list, with a little of what's above it, rather
    /// than at whichever edge bringing it into view left it: what follows it is what was asked for.
    /// </summary>
    private void NearTop(int index)
    {
        if (DocsList.Scroll is not ScrollViewer scroller || DocsList.ContainerFromIndex(index) is not Control row
            || row.TranslatePoint(default, scroller) is not { } at)
        {
            return;
        }

        const double Context = 36;
        scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, scroller.Offset.Y + at.Y - Context));
    }

    private void OnLinkClicked(object? sender, GraphQLDocsLinkEventArgs e)
    {
        if (_docs is not { } docs)
        {
            return;
        }

        if (e.Span.Url is { } url)
        {
            UiWork.Start(() => docs.OpenLinkAsync(url));
        }
        else
        {
            docs.GoTo(e.Span.Target);
        }

        e.Handled = true;
    }

    /// <summary>Enter on a row goes to its own page: a field's, a type's, a directive's.</summary>
    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && DocsList.SelectedItem is GraphQLDocsRow { Target: not null } row && _docs is { } docs)
        {
            docs.GoTo(row.Target);
            e.Handled = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Down from the search box goes into what it found.
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && DocsSearchBox.IsKeyboardFocusWithin && DocsList.ItemCount > 0)
        {
            DocsList.SelectedIndex = Math.Max(DocsList.SelectedIndex, 0);
            DocsList.ScrollIntoView(DocsList.SelectedIndex);
            (DocsList.ContainerFromIndex(DocsList.SelectedIndex) as Control ?? DocsList).Focus(NavigationMethod.Directional);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || _docs is not { } docs)
        {
            return;
        }

        if (docs.SearchText.Length > 0 && DocsSearchBox.IsKeyboardFocusWithin)
        {
            docs.SearchText = "";
        }
        else
        {
            docs.IsOpen = false;
            Dismissed?.Invoke(this, EventArgs.Empty);
        }

        e.Handled = true;
    }

    /// <summary>The mouse's own back and forward buttons, as in a browser.</summary>
    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_docs is not { } docs)
        {
            return;
        }

        if (e.InitialPressMouseButton == MouseButton.XButton1 && docs.BackCommand.CanExecute(null))
        {
            docs.BackCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.InitialPressMouseButton == MouseButton.XButton2 && docs.ForwardCommand.CanExecute(null))
        {
            docs.ForwardCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>The search box, for Ctrl+Shift+D opening the pane by keyboard.</summary>
    internal void FocusSearch()
    {
        if (DocsSearchBox.IsVisible)
        {
            DocsSearchBox.Focus();
        }
        else
        {
            DocsFetchSchemaButton.Focus();
        }
    }
}
