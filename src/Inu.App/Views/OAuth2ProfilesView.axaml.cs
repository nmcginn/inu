using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard in the panel when it opens: in the first profile's name when it's a new,
/// empty one, so typing starts it; otherwise on Save, so Enter keeps what's there.
/// </summary>
public sealed partial class OAuth2ProfilesView : UserControl
{
    public OAuth2ProfilesView()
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
                if (DataContext is ViewModels.OAuth2ProfilesViewModel { Profiles: [{ Name.Length: 0 }] }
                    && this.FindDescendantOfType<TextBox>() is { IsEffectivelyVisible: true } name)
                {
                    name.Focus();
                }
                else if (OAuth2ProfilesSave.IsEffectivelyVisible)
                {
                    OAuth2ProfilesSave.Focus();
                }
            },
            DispatcherPriority.Loaded);
}
