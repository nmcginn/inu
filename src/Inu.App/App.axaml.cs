using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Inu.App.ViewModels;
using Inu.App.Views;

namespace Inu.App;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Headless tests run without a desktop lifetime and create their own windows.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(AppServices.ForThisMachine());
            var window = new MainWindow { DataContext = viewModel };

            // Settings and history load after the window is up, so neither delays it (PLAN §4.9).
            window.Opened += (_, _) => UiWork.Start(() => viewModel.StartAsync(StartupArguments.OpenId(desktop.Args)));
            desktop.ShutdownRequested += new ShutdownAfterCleanup(viewModel.DisposeAsync, () => desktop.Shutdown()).OnShutdownRequested;
            desktop.MainWindow = window;

            // Only for the footprint harness (decision 73); the window is the same either way.
            if (FootprintProbe.IsRequested(desktop.Args))
            {
                FootprintProbe.Attach(window, viewModel, desktop);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
