using System.Runtime.InteropServices;
using Inu.Cli;
using Inu.Core.Handoff;
using Inu.Core.History;

// The only place the CLI touches the real console, environment, and signals. Everything else
// takes them through CliHost so tests can run it in-process (docs/ARCHITECTURE.md).
using var cancel = new CancellationTokenSource();
var interrupts = 0;

// On a Windows console, UTF-8 while inu runs, and the shell's code page back afterwards (decision 42).
using var utf8Console = OperatingSystem.IsWindows() ? WindowsConsole.UseUtf8Output() : null;

// The first Ctrl+C cancels the request, and inu exits 130 as soon as the engine returns (within
// 100 ms). A second one falls through to the default handler, which ends the process at once, so
// the console's code page goes back first. PosixSignal.SIGINT is Ctrl+C on Windows too.
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
{
    if (Interlocked.Increment(ref interrupts) == 1)
    {
        context.Cancel = true;
        cancel.Cancel();
    }
    else
    {
        utf8Console?.Restore();
    }
});

// Ctrl+Break ends inu at once, as it ends curl; the code page goes back first.
using var sigquit = utf8Console is null ? null : PosixSignalRegistration.Create(PosixSignal.SIGQUIT, _ => utf8Console.Restore());

using var stdout = Console.OpenStandardOutput();
using var stderr = Console.OpenStandardError();
using var stdin = Console.OpenStandardInput();
var stdoutIsTerminal = !Console.IsOutputRedirected;

var historyDirectory = HistoryLocation.DefaultDirectory(HistoryLocation.CurrentPlatform, Environment.GetEnvironmentVariable);
var host = new CliHost
{
    Stdout = stdout,
    Stderr = stderr,
    Stdin = stdin,
    StdoutIsTerminal = stdoutIsTerminal,
    StdoutSupportsColor = stdoutIsTerminal && (!OperatingSystem.IsWindows() || WindowsConsole.TryEnableVirtualTerminal()),
    GetEnvironmentVariable = Environment.GetEnvironmentVariable,
    WorkingDirectory = Environment.CurrentDirectory,
    HistoryDirectory = historyDirectory,
    OpenEndpoint = OpenEndpoint.For(HistoryLocation.CurrentPlatform, Environment.UserName, historyDirectory),
    BeforeHandingOff = OperatingSystem.IsWindows() ? WindowsConsole.LetAnyWindowComeToTheFront : null,
};

return await CliApp.RunAsync(args, host, cancel.Token);
