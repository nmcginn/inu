using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Inu.App.ViewModels;
using Inu.App.Views;

namespace Inu.App;

public sealed partial class App : Application
{
    /// <summary>What the window uses, from <c>Program.Main</c>; the real machine's when not given.</summary>
    internal AppServices? Services { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Headless tests run without a desktop lifetime and create their own windows.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(Services ?? AppServices.ForThisMachine().StartLoadingSettings());
            var window = new MainWindow { DataContext = viewModel };

            // Program.Main started reading the settings before Avalonia, so this is almost always
            // done at once and the theme is set before the window shows (decision 119); if not, it
            // applies when the read finishes. StartAsync awaits the same load. History loads after
            // the window is up, so neither delays it (PLAN §4.9).
            UiWork.Start(viewModel.Settings.LoadAsync);
            window.Opened += (_, _) => UiWork.Start(() => viewModel.StartAsync(StartupArguments.OpenId(desktop.Args)));
            desktop.ShutdownRequested += new ShutdownAfterCleanup(viewModel.ConfirmQuitAsync, viewModel.DisposeAsync, () => desktop.Shutdown()).OnShutdownRequested;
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
