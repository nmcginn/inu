using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Inu.App.ViewModels;

namespace Inu.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Tunnelling, so the shortcuts work from inside the body editor and text boxes, which would
        // otherwise take Ctrl+Enter as a newline.
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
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
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // PLAN §4.4: history is polled while the window is visible, not while it's minimised.
        if (change.Property == WindowStateProperty)
        {
            ViewModel?.History.SetActive(WindowState != WindowState.Minimized);
        }
    }

    /// <summary>Ctrl+Enter sends (Cmd+Enter on macOS), Ctrl+T opens a tab, Ctrl+W closes one.</summary>
    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var command = Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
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
