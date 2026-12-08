using System.Runtime.InteropServices;
using Inu.Cli;
using Inu.Core.History;

// The only place the CLI touches the real console, environment, and signals. Everything else
// takes them through CliHost so tests can run it in-process (docs/ARCHITECTURE.md).
using var cancel = new CancellationTokenSource();
var interrupts = 0;

// The first Ctrl+C cancels the request, and inu exits 130 as soon as the engine returns (within
// 100 ms). A second one falls through to the default handler, which ends the process at once.
// PosixSignal.SIGINT is Ctrl+C on Windows too.
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
{
    if (Interlocked.Increment(ref interrupts) == 1)
    {
        context.Cancel = true;
        cancel.Cancel();
    }
});

using var stdout = Console.OpenStandardOutput();
using var stderr = Console.OpenStandardError();
using var stdin = Console.OpenStandardInput();
var stdoutIsTerminal = !Console.IsOutputRedirected;

var host = new CliHost
{
    Stdout = stdout,
    Stderr = stderr,
    Stdin = stdin,
    StdoutIsTerminal = stdoutIsTerminal,
    StdoutSupportsColor = stdoutIsTerminal && (!OperatingSystem.IsWindows() || WindowsConsole.TryEnableVirtualTerminal()),
    GetEnvironmentVariable = Environment.GetEnvironmentVariable,
    WorkingDirectory = Environment.CurrentDirectory,
    HistoryDirectory = HistoryLocation.DefaultDirectory(HistoryLocation.CurrentPlatform, Environment.GetEnvironmentVariable),
};

return await CliApp.RunAsync(args, host, cancel.Token);
