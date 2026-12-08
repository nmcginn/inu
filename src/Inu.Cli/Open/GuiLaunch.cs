using System.ComponentModel;
using System.Diagnostics;
using Inu.Core.History;

namespace Inu.Cli.Open;

/// <summary>How a launch command is run.</summary>
public enum GuiLaunchKind
{
    /// <summary>Windows: the shell starts <c>INU.exe</c>, so it inherits none of inu's handles.</summary>
    ShellExecute,

    /// <summary>macOS: <c>open -a INU --args …</c>; LaunchServices starts the app, and <c>open</c> says if it couldn't.</summary>
    LaunchServices,

    /// <summary>Linux, a development platform: <c>INU</c> beside <c>bin/</c>, started directly with its standard streams cut off.</summary>
    Executable,
}

/// <summary>The command that starts the GUI on an entry. <see cref="FileName"/> is what must exist, except for <c>open</c>.</summary>
public sealed record GuiLaunchCommand(GuiLaunchKind Kind, string FileName, IReadOnlyList<string> Arguments)
{
    public override string ToString() => string.Join(' ', Arguments.Prepend(FileName));
}

/// <summary>Builds and runs the command that starts INU when none is listening for <c>inu open</c>.</summary>
public static class GuiLaunch
{
    /// <summary>The GUI's switch for the entry to open once its window is up.</summary>
    public const string OpenSwitch = "--open";

    /// <summary>
    /// Decision 26: <c>inu</c> lives in <c>bin/</c> beside the GUI, so on Windows (and the Linux
    /// layout, which is the same) INU is in the parent of <paramref name="inuDirectory"/>; on macOS
    /// it is <c>open -a INU --args …</c>, as PLAN says. Pure, so every platform's command is tested
    /// on every platform.
    /// </summary>
    public static GuiLaunchCommand For(HostPlatform platform, string inuDirectory, string id)
    {
        ArgumentNullException.ThrowIfNull(inuDirectory);
        if (platform == HostPlatform.MacOS)
        {
            return new GuiLaunchCommand(GuiLaunchKind.LaunchServices, "open", ["-a", "INU", "--args", OpenSwitch, id]);
        }

        var windows = platform == HostPlatform.Windows;
        char[] separators = windows ? ['\\', '/'] : ['/'];
        var bin = inuDirectory.TrimEnd(separators);
        var cut = bin.LastIndexOfAny(separators);
        var install = cut < 0 ? "." : cut == 0 ? bin[..1] : bin[..cut];
        var separator = windows ? '\\' : '/';
        var gui = install.EndsWith(separator) ? install + "INU" : install + separator + "INU";
        return windows
            ? new GuiLaunchCommand(GuiLaunchKind.ShellExecute, gui + ".exe", [OpenSwitch, id])
            : new GuiLaunchCommand(GuiLaunchKind.Executable, gui, [OpenSwitch, id]);
    }

    /// <summary>How long <c>open</c> may take to hand the app to LaunchServices before inu gives up on it.</summary>
    private static readonly TimeSpan LaunchServicesTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Starts the GUI and returns without waiting for it, or says why it couldn't. Only <c>open</c>
    /// on macOS is waited for, because it exits as soon as the app has started and its exit code is
    /// the only way to hear that the app wasn't found.
    /// </summary>
    public static async Task<string?> RunAsync(GuiLaunchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Kind != GuiLaunchKind.LaunchServices && !File.Exists(command.FileName))
        {
            return $"couldn't find the INU app at '{command.FileName}'. inu open starts the INU installed beside inu's own folder; "
                + "open INU yourself, or run the inu that came with it.";
        }

        var start = new ProcessStartInfo(command.FileName)
        {
            UseShellExecute = command.Kind == GuiLaunchKind.ShellExecute,
        };

        if (command.Kind == GuiLaunchKind.ShellExecute)
        {
            // The id is hex and the switch is fixed, so there is nothing to quote.
            start.Arguments = string.Join(' ', command.Arguments);
        }
        else
        {
            foreach (var argument in command.Arguments)
            {
                start.ArgumentList.Add(argument);
            }

            // Not inu's own streams: a GUI holding them open would keep 'inu open | cat' waiting
            // until the window closed.
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
        }

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return $"couldn't start INU ({command.FileName}): {e.Message}.";
        }

        if (process is null)
        {
            // ShellExecute handed the launch to an already running process; nothing to wait for.
            return null;
        }

        using (process)
        {
            if (command.Kind == GuiLaunchKind.ShellExecute)
            {
                return null;
            }

            process.StandardInput.Close();
            if (command.Kind == GuiLaunchKind.Executable)
            {
                process.StandardOutput.Close();
                process.StandardError.Close();
                return null;
            }

            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LaunchServicesTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return $"'{command}' didn't finish within {LaunchServicesTimeout.TotalSeconds:0} seconds, so INU may not have started.";
            }

            await output.ConfigureAwait(false);
            var said = (await errors.ConfigureAwait(false)).Trim();
            return process.ExitCode == 0
                ? null
                : $"couldn't start INU: '{command}' said: {(said.Length > 0 ? said : $"exit code {process.ExitCode}")}. "
                    + "If INU.app isn't in Applications, open it once from where it is so macOS knows where to find it.";
        }
    }
}
