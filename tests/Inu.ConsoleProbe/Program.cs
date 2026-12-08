using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// inu-console-probe <codePage> <program> [args...]
//   On a Windows console: sets the console's output code page to <codePage>, as a user's shell
//   would have it, runs <program> on the same console, and prints one line once it exits:
//   "probe: exit <code> code page <before> -> <after>". The probe survives the Ctrl+C meant for
//   the program, so the line still comes. Exit 2 on a usage error or off Windows.
if (!OperatingSystem.IsWindows() || args.Length < 2 || !uint.TryParse(args[0], CultureInfo.InvariantCulture, out var codePage))
{
    Console.Error.WriteLine("usage (Windows only): <codePage> <program> [args...]");
    return 2;
}

// A shell turns Ctrl+C on for what it runs, whatever it inherited: ignoring Ctrl+C is a flag a
// process passes to its children, and the test host may have it set. Then the probe survives the
// Ctrl+C meant for the program with a handler, which, unlike the flag, isn't inherited.
Native.SetConsoleCtrlHandler(0, false);
Console.CancelKeyPress += (_, e) => e.Cancel = true;

if (!Native.SetConsoleOutputCP(codePage))
{
    Console.Error.WriteLine($"probe: couldn't set code page {codePage}");
    return 2;
}

var before = Native.GetConsoleOutputCP();
var start = new ProcessStartInfo(args[1]) { UseShellExecute = false };
foreach (var arg in args.Skip(2))
{
    start.ArgumentList.Add(arg);
}

using var process = Process.Start(start)!;
process.WaitForExit();
var after = Native.GetConsoleOutputCP();

// ASCII only, so the code page this is written in doesn't matter.
Console.Out.Write($"\r\nprobe: exit {process.ExitCode} code page {before} -> {after}\r\n");
Console.Out.Flush();
return 0;

internal static partial class Native
{
    [LibraryImport("kernel32.dll")]
    internal static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetConsoleOutputCP(uint codePage);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetConsoleCtrlHandler(nint handlerRoutine, [MarshalAs(UnmanagedType.Bool)] bool add);
}
