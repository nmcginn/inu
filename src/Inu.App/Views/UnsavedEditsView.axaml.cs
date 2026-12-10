using Avalonia.Controls;
using Avalonia.Threading;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard on Save as the panel opens, so Enter saves and Escape cancels, and the
/// editor under it, which had the focus, takes no keystrokes meant for the panel.
/// </summary>
public sealed partial class UnsavedEditsView : UserControl
{
    public UnsavedEditsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => FocusSave();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        FocusSave();
    }

    private void FocusSave() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (UnsavedEditsSave.IsEffectivelyVisible)
                {
                    UnsavedEditsSave.Focus();
                }
            },
            DispatcherPriority.Loaded);
}
