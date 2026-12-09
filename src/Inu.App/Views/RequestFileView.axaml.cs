using Avalonia.Controls;
using Avalonia.Threading;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard where the panel starts: the URL of a new request, the name of one being
/// renamed (selected, so typing replaces it), or the folder of one being moved.
/// </summary>
public sealed partial class RequestFileView : UserControl
{
    public RequestFileView()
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
                switch ((DataContext as RequestFileViewModel)?.Action)
                {
                    case RequestFileAction.Create when RequestFileUrl.IsEffectivelyVisible:
                        RequestFileUrl.Focus();
                        break;
                    case RequestFileAction.Rename when RequestFileName.IsEffectivelyVisible:
                        RequestFileName.Focus();
                        RequestFileName.SelectAll();
                        break;
                    case RequestFileAction.Move when RequestFileFolder.IsEffectivelyVisible:
                        RequestFileFolder.Focus();
                        break;
                }
            },
            DispatcherPriority.Loaded);
}
