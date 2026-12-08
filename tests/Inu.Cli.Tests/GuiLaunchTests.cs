using System.Diagnostics;
using Inu.Cli.Open;
using Inu.Core.History;

namespace Inu.Cli.Tests;

/// <summary>
/// The command <c>inu open</c> starts INU with when nothing is listening (decision 26): built for
/// every platform on every platform, and run for real where a test can stand in for the app.
/// </summary>
public sealed class GuiLaunchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(@"C:\Program Files\INU\bin", @"C:\Program Files\INU\INU.exe")]
    [InlineData(@"C:\Program Files\INU\bin\", @"C:\Program Files\INU\INU.exe")]
    [InlineData(@"C:\Users\柴犬\Apps\INU\bin", @"C:\Users\柴犬\Apps\INU\INU.exe")]
    [InlineData(@"D:\bin", @"D:\INU.exe")]
    [InlineData(@"\\server\share\INU\bin", @"\\server\share\INU\INU.exe")]
    public void On_Windows_it_starts_INU_exe_from_the_folder_above_inus_own_through_the_shell(string inuDirectory, string expected)
    {
        var command = GuiLaunch.For(HostPlatform.Windows, inuDirectory, "7f3a2c01");

        Assert.Equal(GuiLaunchKind.ShellExecute, command.Kind);
        Assert.Equal(expected, command.FileName);
        Assert.Equal(["--open", "7f3a2c01"], command.Arguments);
    }

    [Fact]
    public void On_macOS_it_asks_LaunchServices_for_INU_with_the_id_as_its_arguments()
    {
        var command = GuiLaunch.For(HostPlatform.MacOS, "/Applications/INU.app/Contents/MacOS/bin", "7f3a2c01");

        Assert.Equal(GuiLaunchKind.LaunchServices, command.Kind);
        Assert.Equal("open", command.FileName);
        Assert.Equal(["-a", "INU", "--args", "--open", "7f3a2c01"], command.Arguments);
        Assert.Equal("open -a INU --args --open 7f3a2c01", command.ToString());
    }

    [Theory]
    [InlineData("/opt/INU/bin", "/opt/INU/INU")]
    [InlineData("/opt/INU/bin/", "/opt/INU/INU")]
    [InlineData("/bin", "/INU")]
    public void On_Linux_it_starts_INU_from_the_folder_above_inus_own(string inuDirectory, string expected)
    {
        var command = GuiLaunch.For(HostPlatform.Linux, inuDirectory, "7f3a2c01");

        Assert.Equal(GuiLaunchKind.Executable, command.Kind);
        Assert.Equal(expected, command.FileName);
        Assert.Equal(["--open", "7f3a2c01"], command.Arguments);
    }

    [Fact]
    public async Task A_missing_INU_is_reported_with_where_it_was_looked_for()
    {
        var install = TempDirectory.CreateEmpty();
        var command = GuiLaunch.For(OperatingSystem.IsWindows() ? HostPlatform.Windows : HostPlatform.Linux, Path.Combine(install, "bin"), "7f3a2c01");

        var error = await GuiLaunch.RunAsync(command, Token);

        Assert.NotNull(error);
        Assert.Contains($"couldn't find the INU app at '{command.FileName}'", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task On_Linux_INU_is_started_with_the_id_and_inu_does_not_wait_for_it_or_lend_it_its_output()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A shell script stands in for INU.");
        var install = TempDirectory.CreateEmpty();
        var record = Path.Combine(install, "launched.txt");
        var gui = Path.Combine(install, "INU");

        // Stands in for the GUI: records its pid and arguments first, then writes to the output it
        // was given (inu has closed its end), and stays running as a window would. The record comes
        // first because macOS's sh keeps a write that failed on a closed pipe in its buffer and
        // flushes it into the next redirection.
        await File.WriteAllTextAsync(gui, $"#!/bin/sh\nprintf '%s\\n' $$ \"$@\" > '{record}.tmp'\nmv '{record}.tmp' '{record}'\necho 'from INU'\necho 'from INU' >&2\nexec sleep 30\n", Token);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(gui, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var command = GuiLaunch.For(HostPlatform.Linux, Path.Combine(install, "bin"), "7f3a2c01");

        var error = await GuiLaunch.RunAsync(command, Token);

        Assert.Null(error);
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(record))
        {
            Assert.True(deadline.ElapsedMilliseconds < 10_000, "INU never started");
            await Task.Delay(20, Token);
        }

        var lines = (await File.ReadAllTextAsync(record, Token)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var stand_in = Process.GetProcessById(int.Parse(lines[0], System.Globalization.CultureInfo.InvariantCulture));
        // Still running: inu returned without waiting for INU, and didn't take INU down with it.
        Assert.False(stand_in.HasExited, "INU had exited by the time inu returned");
        stand_in.Kill();
        Assert.Equal(["--open", "7f3a2c01"], lines[1..]);
    }
}
