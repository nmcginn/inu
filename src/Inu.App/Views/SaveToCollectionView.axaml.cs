using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard where the next step is: in the name, selected, when the panel opens, so a
/// suggested name is kept with Enter or replaced by typing; on Done once the request is saved.
/// </summary>
public sealed partial class SaveToCollectionView : UserControl
{
    private SaveToCollectionViewModel? _subscribed;

    public SaveToCollectionView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => FocusName();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnViewModelChanged;
        }

        base.OnDataContextChanged(e);
        _subscribed = DataContext as SaveToCollectionViewModel;
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged += OnViewModelChanged;
            FocusName();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SaveToCollectionViewModel.IsSaved) && _subscribed is { IsSaved: true })
        {
            Dispatcher.UIThread.Post(() => SaveDone.Focus(), DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(SaveToCollectionViewModel.IsLoaded))
        {
            // The suggestion arrives just after this, and after the panel took the focus: select
            // it once it's in, so typing replaces it.
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (SaveName.IsFocused)
                    {
                        SaveName.SelectAll();
                    }
                },
                DispatcherPriority.Background);
        }
    }

    private void FocusName() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (_subscribed is { IsEditing: true } && SaveName.IsEffectivelyVisible)
                {
                    SaveName.Focus();
                    SaveName.SelectAll();
                }
            },
            DispatcherPriority.Loaded);
}
