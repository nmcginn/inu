using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace Inu.Cli.Tests;

/// <summary>
/// The built inu on a real Windows console (a pseudoconsole, as Windows Terminal uses), started by
/// a probe that plays the user's shell: it sets the console's code page first and reports it again
/// once inu has exited. These are the console paths the Linux tests can't reach (decision 42, M6).
/// Each skips elsewhere; CI runs them on its Windows runner.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsConsoleTests(ServerFixture fixture)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Theory(Timeout = 120_000)]
    [InlineData(437)]
    [InlineData(1252)]
    public async Task Non_ASCII_JSON_on_a_console_with_a_legacy_code_page_shows_as_written_and_the_code_page_is_put_back(int codePage)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows consoles only.");
        fixture.Server.RouteBytes($"/console/text/{codePage}", "{\"name\":\"柴犬\",\"cafe\":\"café ü ß €\"}"u8.ToArray(), ("Content-Type", "application/json"));

        using var console = StartOnConsole(codePage, "send", fixture.Server.Url($"/console/text/{codePage}"));
        await console.WaitForTextAsync("probe: exit", Patience, TestContext.Current.CancellationToken);

        Assert.Contains($"probe: exit 0 code page {codePage} -> {codePage}", console.Text, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"柴犬\"", console.Text, StringComparison.Ordinal);
        Assert.Contains("\"cafe\": \"café ü ß €\"", console.Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 120_000)]
    public async Task JSON_on_a_Windows_console_is_coloured_and_no_escape_code_shows_as_text()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows consoles only.");
        fixture.Server.RouteBytes("/console/colour", "{\"good\":true,\"name\":\"shiba\"}"u8.ToArray(), ("Content-Type", "application/json"));

        using var console = StartOnConsole(437, "send", fixture.Server.Url("/console/colour"));
        await console.WaitForTextAsync("probe: exit", Patience, TestContext.Current.CancellationToken);

        Assert.Contains("probe: exit 0", console.Text, StringComparison.Ordinal);
        Assert.Contains("{\r\n  \"good\": true,\r\n  \"name\": \"shiba\"\r\n}", NormaliseLines(console.Text), StringComparison.Ordinal);
        // The console drew the property name in a colour (an SGR foreground: 30-37, 90-97, or 38;…)...
        Assert.Matches(Foreground(), console.Output[..console.Output.IndexOf("good", StringComparison.Ordinal)]);
        // ...and printed none of inu's escape codes as characters, as it does without VT processing.
        Assert.DoesNotContain("[0m", console.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("←", console.Text, StringComparison.Ordinal);
    }

    [Fact(Timeout = 120_000)]
    public async Task Ctrl_C_on_a_Windows_console_mid_request_exits_130_promptly_and_puts_the_code_page_back()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows consoles only.");
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Server.Route("/console/hang", async context =>
        {
            arrived.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });

        using var console = StartOnConsole(437, "send", fixture.Server.Url("/console/hang"));
        await arrived.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        console.PressCtrlC();
        await console.WaitForTextAsync("probe: exit", Patience, TestContext.Current.CancellationToken);
        clock.Stop();

        Assert.Contains("probe: exit 130 code page 437 -> 437", console.Text, StringComparison.Ordinal);
        // The request stops within 100 ms (ExitCodeTests); this adds a JIT runtime's teardown and the
        // probe noticing, as BuiltBinaryTests' SIGINT test does on Unix.
        Assert.True(clock.ElapsedMilliseconds < 2000, $"inu took {clock.ElapsedMilliseconds} ms to exit after Ctrl+C.");
    }

    [Fact(Timeout = 120_000)]
    public async Task Ctrl_C_while_a_body_over_8_MB_downloads_leaves_no_temporary_file_on_Windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows consoles only.");
        fixture.Server.Route("/console/spill", async context =>
        {
            // 9 MB, so the body has moved to a temporary file (decision 70), then nothing more.
            var part = new byte[1024 * 1024];
            for (var i = 0; i < 9; i++)
            {
                await context.Response.Body.WriteAsync(part, context.RequestAborted);
            }

            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        });

        var home = TempDirectory.CreateEmpty();
        using var console = StartOnConsoleWithHome(437, home, "send", "-o", Path.Join(home, "out.bin"), fixture.Server.Url("/console/spill"));
        var spillDirectory = Path.Join(BuiltBinaryTests.TempOf(home), "inu");
        // On Windows the file has a name until it is closed, so the test can see it's really there.
        await WaitUntilAsync(() => Directory.Exists(spillDirectory) && Directory.EnumerateFiles(spillDirectory, "*.inu-body").Any(), "a temporary body file to appear");
        console.PressCtrlC();
        await console.WaitForTextAsync("probe: exit", Patience, TestContext.Current.CancellationToken);

        Assert.Contains("probe: exit 130", console.Text, StringComparison.Ordinal);
        await BuiltBinaryTests.AssertEmptiesAsync(spillDirectory);
    }

    /// <summary>The probe, on a new console, running the built inu with its data and temporary directories in a test folder.</summary>
    private static WindowsPseudoConsole StartOnConsole(int codePage, params string[] inuArgs) =>
        StartOnConsoleWithHome(codePage, TempDirectory.CreateEmpty(), inuArgs);

    private static WindowsPseudoConsole StartOnConsoleWithHome(int codePage, string home, params string[] inuArgs)
    {
        var inu = BuiltBinaryTests.StartInfoWithHome(home, inuArgs);
        var probe = Path.Combine(AppContext.BaseDirectory, "Inu.ConsoleProbe.dll");
        Assert.True(File.Exists(probe), $"Expected the console probe at {probe}.");

        var arguments = new List<string> { inu.FileName, "exec", probe, codePage.ToString(System.Globalization.CultureInfo.InvariantCulture), inu.FileName };
        arguments.AddRange(inu.ArgumentList);
        var environment = inu.Environment.Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value!, StringComparer.OrdinalIgnoreCase);
        // A pseudoconsole is a terminal whatever the test host's environment says.
        environment.Remove("NO_COLOR");
        environment.Remove("TERM");
        return WindowsPseudoConsole.Start(string.Join(' ', arguments.Select(Quote)), environment);
    }

    /// <summary>Quotes one argument the way CommandLineToArgvW reads it back.</summary>
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(c => c is ' ' or '\t' or '"'))
        {
            return argument;
        }

        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            quoted.Append('\\', c == '"' ? (backslashes * 2) + 1 : backslashes).Append(c);
            backslashes = 0;
        }

        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    private static string NormaliseLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Gave up waiting for {what}.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [GeneratedRegex(@"\x1b\[[0-9;]*(3[0-7]|9[0-7]|38;[0-9;]+)m")]
    private static partial Regex Foreground();
}
