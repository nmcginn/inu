using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Inu.App.ViewModels;

namespace Inu.App;

/// <summary>
/// What the footprint harness (<c>bench/Inu.Footprint</c>, decision 73) needs from the real app to
/// time it and read its memory from outside: <c>INU --footprint</c> says on stdout when the window
/// is interactive, sends a request when told on stdin, says when the response is on screen, and
/// quits when told. Nothing else changes: the window, the engine, and history are the ones a user
/// gets. Without the switch none of this runs.
///
/// <para>stdout lines: <c>ready</c>, then <c>shown</c> after each send. stdin lines: <c>send &lt;url&gt;</c>
/// and <c>quit</c>; the end of stdin quits too.</para>
/// </summary>
internal static class FootprintProbe
{
    public const string Switch = "--footprint";

    public static bool IsRequested(IReadOnlyList<string>? args) => args?.Contains(Switch, StringComparer.Ordinal) == true;

    public static void Attach(Window window, MainWindowViewModel viewModel, IClassicDesktopStyleApplicationLifetime desktop)
    {
        window.Opened += (_, _) => UiWork.Start(() => ReportReadyAsync(window, viewModel, desktop));
    }

    private static async Task ReportReadyAsync(Window window, MainWindowViewModel viewModel, IClassicDesktopStyleApplicationLifetime desktop)
    {
        await NextFramesRenderedAsync(window);
        // Interactive: the first frame is on screen and the UI thread has nothing queued
        // ahead of input. Background is below input and rendering.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Say("ready");

        var commands = new Thread(() => ReadCommands(window, viewModel, desktop)) { IsBackground = true, Name = "footprint commands" };
        commands.Start();
    }

    private static void ReadCommands(Window window, MainWindowViewModel viewModel, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // A blocking read on its own thread: stdin is a pipe from the harness, and nothing on the
        // UI thread waits for it.
        while (Console.In.ReadLine() is { } line)
        {
            if (line.StartsWith("send ", StringComparison.Ordinal))
            {
                var url = line["send ".Length..];
                Dispatcher.UIThread.Post(() => UiWork.Start(() => SendAndReportAsync(window, viewModel, url)));
            }
            else if (line == "quit")
            {
                break;
            }
        }

        Dispatcher.UIThread.Post(() => desktop.Shutdown());
    }

    private static async Task SendAndReportAsync(Window window, MainWindowViewModel viewModel, string url)
    {
        var tab = viewModel.SelectedTab!;
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RequestTabViewModel.ShowResponse) && tab.ShowResponse)
            {
                shown.TrySetResult();
            }
        }

        tab.PropertyChanged += OnChanged;
        tab.Url = url;
        // The Send button's command: the same path a click takes, history save included.
        var sending = tab.SendCommand.ExecuteAsync(null);
        await shown.Task;
        tab.PropertyChanged -= OnChanged;
        await NextFramesRenderedAsync(window);
        Say("shown");
        await sending;
    }

    /// <summary>Completes once a frame has been rendered after the call: the second animation frame callback runs after the first frame is drawn.</summary>
    private static Task NextFramesRenderedAsync(TopLevel topLevel)
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        topLevel.RequestAnimationFrame(_ => topLevel.RequestAnimationFrame(_ => rendered.TrySetResult()));
        return rendered.Task;
    }

    private static void Say(string line)
    {
        Console.Out.Write(line + "\n");
        Console.Out.Flush();
    }
}
