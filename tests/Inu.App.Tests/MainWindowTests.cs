using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Inu.App.ViewModels;
using Inu.App.Views;
using Inu.Core;

namespace Inu.App.Tests;

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public void The_main_window_constructs_and_shows_headlessly()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel() };

        window.Show();

        Assert.True(window.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void The_main_window_takes_its_title_and_text_from_the_view_model_through_compiled_bindings()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel() };
        window.Show();

        Assert.Equal("INU", window.Title);
        var versionText = window.FindControl<TextBlock>("VersionText");
        Assert.NotNull(versionText);
        Assert.Equal($"INU {ProductInfo.Version}", versionText.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void The_main_window_renders_a_frame()
    {
        var window = new MainWindow { DataContext = new MainWindowViewModel() };
        window.Show();

        using var frame = window.CaptureRenderedFrame();

        Assert.NotNull(frame);
        Assert.Equal(960, frame.PixelSize.Width);
        Assert.Equal(640, frame.PixelSize.Height);

        // Set INU_TEST_FRAMES to a directory to keep the frame for a human to look at.
        if (Environment.GetEnvironmentVariable("INU_TEST_FRAMES") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, "main-window.png"), new PngBitmapEncoderOptions());
        }

        window.Close();
    }
}
