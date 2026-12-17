using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard on Browse… for the export as the panel opens (or in the path box, when
/// there's no dialog), imports on Ctrl+Enter (Cmd+Enter on macOS), and moves the keyboard to
/// Close once the import is done, so Enter or Escape leaves the report.
/// </summary>
public sealed partial class ImportCollectionView : UserControl
{
    private ImportCollectionViewModel? _watched;

    public ImportCollectionView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(
            () => (ImportBrowseExport.IsVisible ? (Control)ImportBrowseExport : ImportExportPath).Focus(),
            DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, OnImportKey, RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnModelChanged;
        }

        _watched = DataContext as ImportCollectionViewModel;
        if (_watched is not null)
        {
            _watched.PropertyChanged += OnModelChanged;
        }
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ImportCollectionViewModel.IsDone) && _watched is { IsDone: true })
        {
            Dispatcher.UIThread.Post(() => ImportClose.Focus(), DispatcherPriority.Loaded);
        }
    }

    private void OnImportKey(object? sender, KeyEventArgs e)
    {
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.Enter && e.KeyModifiers == command && _watched?.ImportCommand.CanExecute(null) == true)
        {
            e.Handled = true;
            _watched.ImportCommand.Execute(null);
        }
    }
}
