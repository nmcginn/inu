using Avalonia;

namespace Inu.App;

internal static class Program
{
    // Nothing may touch Avalonia before AppMain is called: types are not ready yet.
    [STAThread]
    public static int Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Also used by the visual designer, which finds it by name.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
