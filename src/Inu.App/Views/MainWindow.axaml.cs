using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inu.App.ViewModels;

namespace Inu.App.Views;

public sealed partial class MainWindow : Window
{
    /// <summary>
    /// The panel opens over the window and the flyout it was opened from goes, as a menu would. Not a
    /// bound command: closing the flyout takes the button's DataContext with it before a command runs.
    /// </summary>
    private void OnOAuth2ProfilesClick(object? sender, RoutedEventArgs e)
    {
        SettingsButton.Flyout?.Hide();
        ViewModel?.OpenOAuth2ProfilesCommand.Execute(null);
    }

    /// <summary>How far one notch of the wheel moves the tab strip.</summary>
    private const double TabsWheelStep = 48;

    /// <summary>
    /// The tab strip scrolls only sideways (M36), and a scroll viewer moves sideways only for a
    /// horizontal wheel or Shift, so an ordinary wheel over the tabs moves them along as well.
    /// </summary>
    private void OnTabsWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.X != 0 || e.Delta.Y == 0 || TabsScroll.Extent.Width <= TabsScroll.Viewport.Width)
        {
            return;
        }

        var most = TabsScroll.Extent.Width - TabsScroll.Viewport.Width;
        TabsScroll.Offset = TabsScroll.Offset.WithX(Math.Clamp(TabsScroll.Offset.X - (e.Delta.Y * TabsWheelStep), 0, most));
        e.Handled = true;
    }

    public MainWindow()
    {
        InitializeComponent();

        // Tunnelling, so the shortcuts work from inside the body editor and text boxes, which would
        // otherwise take Ctrl+Enter as a newline.
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        TabsScroll.AddHandler(PointerWheelChangedEvent, OnTabsWheel, RoutingStrategies.Tunnel);
        HistoryList.Tapped += (_, _) => OpenSelectedEntry();
        HistoryList.AddHandler(
            KeyDownEvent,
            (_, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
                {
                    OpenSelectedEntry();
                    e.Handled = true;
                }
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        // The menu shows the platform's own shortcut: Cmd+S on macOS, Ctrl+S elsewhere.
        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        SaveEntryToCollection.InputGesture = new KeyGesture(Key.S, command);
        NewHttpTabItem.InputGesture = new KeyGesture(Key.T, command);
        NewGraphQLTabItem.InputGesture = new KeyGesture(Key.G, command | KeyModifiers.Shift);

        // Collections: a tap or Enter opens a request or opens and closes a folder; the arrow keys
        // expand and collapse, as in a tree; F2 renames a request.
        CollectionList.Tapped += (_, _) => OpenSelectedRow();
        CollectionList.AddHandler(
            KeyDownEvent,
            (_, e) =>
            {
                if (e.KeyModifiers != KeyModifiers.None || ViewModel?.Collections.SelectedRow is not { } row)
                {
                    return;
                }

                switch (e.Key)
                {
                    case Key.Enter:
                        OpenSelectedRow();
                        e.Handled = true;
                        break;
                    case Key.Right:
                        ViewModel.Collections.SetExpanded(row, true);
                        e.Handled = true;
                        break;
                    case Key.Left:
                        ViewModel.Collections.SetExpanded(row, false);
                        e.Handled = true;
                        break;
                    case Key.F2:
                        // Only for a request: a folder can't be renamed yet (decision 95).
                        if (ViewModel.RenameRequestCommand.CanExecute(row))
                        {
                            ViewModel.RenameRequestCommand.Execute(row);
                        }

                        e.Handled = true;
                        break;
                }
            },
            RoutingStrategies.Tunnel);

        // Coming back to INU after editing a collection elsewhere checks it at once (decision 96).
        Activated += (_, _) => ViewModel?.Collections.CheckSoon();

        // A middle click closes the tab under it, as in a browser, asking first as its button does.
        Tabs.AddHandler(
            PointerReleasedEvent,
            (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Middle
                    && (e.Source as StyledElement)?.DataContext is RequestTabViewModel tab
                    && ViewModel is { IsPanelOpen: false } vm)
                {
                    vm.CloseTabCommand.Execute(tab);
                    e.Handled = true;
                }
            },
            RoutingStrategies.Bubble,
            handledEventsToo: true);
    }

    /// <summary>
    /// Closing the window with collection tabs open waits for <see cref="MainWindowViewModel.ConfirmQuitAsync"/>
    /// (decision 124), which asks about any whose files don't have their edits, and closes it again
    /// once it says yes. INU's own shutdown (Cmd+Q, or the system's) asks in the same place before
    /// it gets here, and isn't held.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (e.Cancel || e.CloseReason != WindowCloseReason.WindowClosing || ViewModel is not { } vm || vm.CanQuitWithoutAsking)
        {
            return;
        }

        e.Cancel = true;
        UiWork.Start(async () =>
        {
            if (await vm.ConfirmQuitAsync().ConfigureAwait(true))
            {
                Close();
            }
        });
    }

    private MainWindowViewModel? _subscribed;

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_subscribed is not null)
        {
            _subscribed.ActivationRequested -= OnActivationRequested;
        }

        base.OnDataContextChanged(e);
        _subscribed = ViewModel;
        if (_subscribed is not null)
        {
            _subscribed.ActivationRequested += OnActivationRequested;
        }
    }

    /// <summary>
    /// <c>inu open</c> handed over an entry: show the window, restored if it was minimised, in
    /// front. On Windows that works because inu allowed it first; otherwise the taskbar button flashes.
    /// </summary>
    private void OnActivationRequested(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // PLAN §4.4: history is polled while the window is visible, not while it's minimised.
        if (change.Property == WindowStateProperty)
        {
            ViewModel?.History.SetActive(WindowState != WindowState.Minimized);
            ViewModel?.Collections.SetActive(WindowState != WindowState.Minimized);
        }
    }

    /// <summary>
    /// Ctrl+Enter sends (Cmd+Enter on macOS), Ctrl+T opens a tab, Ctrl+W closes one, Ctrl+O opens a
    /// collection, Ctrl+S saves the tab's last send, or the history entry selected, into a collection,
    /// Ctrl+Shift+V opens a pasted curl command, Ctrl+Shift+G a GraphQL tab, and Ctrl+Shift+D shows or
    /// hides a GraphQL tab's docs.
    /// </summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        // While a panel is open, the keyboard is its own: Ctrl+Enter mustn't send the tab under it.
        if (vm.IsPanelOpen)
        {
            return;
        }

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.Key == Key.V && e.KeyModifiers == (command | KeyModifiers.Shift))
        {
            // Paste a curl command (decision 138), from anywhere in the window.
            vm.OpenPasteCurlCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.D && e.KeyModifiers == (command | KeyModifiers.Shift))
        {
            // The schema's docs beside a GraphQL query (M32).
            if (vm.SelectedTab is { ShowsGraphQLBody: true } tab)
            {
                this.GetVisualDescendants().OfType<RequestTabView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, tab))?.ToggleDocs();
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.G && e.KeyModifiers == (command | KeyModifiers.Shift))
        {
            // New tab's GraphQL choice (M30); Ctrl+T stays HTTP.
            vm.NewGraphQLTabCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != command)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                vm.SendSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.T:
                vm.NewTabCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.W:
                vm.CloseTabCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.S:
                // In the history list, the entry selected there; on a collection's own request, its
                // edits into its file (decision 105); anywhere else, the tab's last send.
                if (HistoryList.IsKeyboardFocusWithin)
                {
                    vm.SaveEntryToCollectionCommand.Execute(null);
                }
                else if (vm.SelectedTab is { IsCollectionRequest: true } collectionTab)
                {
                    if (collectionTab.SaveCommand.CanExecute(null))
                    {
                        collectionTab.SaveCommand.Execute(null);
                    }
                }
                else if (vm.SelectedTab?.SaveToCollectionCommand.CanExecute(null) == true)
                {
                    vm.SelectedTab.SaveToCollectionCommand.Execute(null);
                }

                e.Handled = true;
                break;
            case Key.O:
                Sidebar.SelectedItem = CollectionsTab;
                vm.Collections.PickCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OpenSelectedRow()
    {
        if (ViewModel is { } vm && vm.Collections.SelectedRow is { } row)
        {
            vm.OpenCollectionRowCommand.Execute(row);
        }
    }

    private void OpenSelectedEntry()
    {
        if (ViewModel is { } vm && vm.History.SelectedItem is { } item)
        {
            vm.OpenEntryCommand.Execute(item);
        }
    }
}
