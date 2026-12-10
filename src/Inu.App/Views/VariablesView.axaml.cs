using Avalonia.Controls;
using Avalonia.Threading;

namespace Inu.App.Views;

/// <summary>Puts the keyboard in the panel when it opens: on Save, so Enter keeps what's there and Tab reaches every row.</summary>
public sealed partial class VariablesView : UserControl
{
    public VariablesView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => FocusFirst();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        FocusFirst();
    }

    private void FocusFirst() =>
        Dispatcher.UIThread.Post(
            () =>
            {
                if (VariablesSave.IsEffectivelyVisible)
                {
                    VariablesSave.Focus();
                }
            },
            DispatcherPriority.Loaded);
}
