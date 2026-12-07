using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Inu.App.Tests.TestAppBuilder))]

namespace Inu.App.Tests;

public static class TestAppBuilder
{
    // The real App (theme, resources), on the headless platform with Skia rendering.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
