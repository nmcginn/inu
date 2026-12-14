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

        ShowQueryIfAsked();
    }

    private void OnTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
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
