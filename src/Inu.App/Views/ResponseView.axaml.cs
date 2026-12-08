using Avalonia.Controls;

namespace Inu.App.Views;

public sealed partial class ResponseView : UserControl
{
    public ResponseView()
    {
        InitializeComponent();
        EditorSetup.Configure(ResponseBody);
    }
}
