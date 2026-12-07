using Inu.Core;

namespace Inu.App.ViewModels;

public sealed class MainWindowViewModel
{
    public string Title { get; } = ProductInfo.Name;

    public string VersionText { get; } = $"{ProductInfo.Name} {ProductInfo.Version}";
}
