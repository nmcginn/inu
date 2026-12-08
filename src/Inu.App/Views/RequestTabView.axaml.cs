using Avalonia.Controls;
using Avalonia.Interactivity;
using Inu.App.ViewModels;

namespace Inu.App.Views;

public sealed partial class RequestTabView : UserControl
{
    public RequestTabView()
    {
        InitializeComponent();
        EditorSetup.Configure(BodyEditor);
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
