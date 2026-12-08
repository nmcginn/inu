using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Inu.App.ViewModels;
using Inu.App.Views;

namespace Inu.App.Tests;

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public async Task The_main_window_constructs_and_shows_headlessly_with_one_empty_request_tab()
    {
        await using var vm = new MainWindowViewModel(AppTestKit.Services());
        var window = new MainWindow { DataContext = vm };

        window.Show();

        Assert.True(window.IsVisible);
        Assert.Equal("INU", window.Title);
        var tab = Assert.Single(vm.Tabs);
        Assert.Same(tab, vm.SelectedTab);
        Assert.Equal("New request", tab.Title);
        Assert.NotNull(window.Named<TextBox>("UrlBox"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_main_window_renders_a_frame()
    {
        await using var vm = new MainWindowViewModel(AppTestKit.Services());
        var window = new MainWindow { DataContext = vm };
        window.Show();

        using var frame = window.CaptureRenderedFrame();

        Assert.NotNull(frame);
        Assert.Equal(1200, frame.PixelSize.Width);
        Assert.Equal(760, frame.PixelSize.Height);
        Frames.Keep(frame, "main-window-empty");
        window.Close();
    }
}

/// <summary>Set INU_TEST_FRAMES to a directory to keep captured frames and measurements for a human to look at.</summary>
internal static class Frames
{
    /// <summary>Appends one line to measurements.txt there: the numbers a PR description quotes.</summary>
    public static void Measured(string line)
    {
        if (Environment.GetEnvironmentVariable("INU_TEST_FRAMES") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "measurements.txt"), line + Environment.NewLine);
        }
    }

    public static void Keep(WriteableBitmap? frame, string name)
    {
        if (frame is not null && Environment.GetEnvironmentVariable("INU_TEST_FRAMES") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
        }
    }
}
