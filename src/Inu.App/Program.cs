using Avalonia;

namespace Inu.App;

internal static class Program
{
    // Nothing may touch Avalonia before AppMain is called: types are not ready yet.
    [STAThread]
    public static int Main(string[] args)
    {
        // The settings are read while Avalonia starts, which takes far longer, so the window is
        // made knowing its theme and never shows a frame in the other one (decision 119).
        var services = AppServices.ForThisMachine().StartLoadingSettings();
        return WithPlatform(AppBuilder.Configure(() => new App { Services = services })).StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer, which finds it by name.
    public static AppBuilder BuildAvaloniaApp() => WithPlatform(AppBuilder.Configure<App>());

    private static AppBuilder WithPlatform(AppBuilder builder) => builder.UsePlatformDetect().LogToTrace();
}
