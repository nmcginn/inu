using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Inu.Cli;

/// <summary>
/// What inu asks of a Windows console. Colour: consoles print ANSI colour codes as text unless
/// virtual-terminal processing is on; Windows Terminal turns it on, the classic console host
/// doesn't, so inu asks for it and prints without colour if the console says no. Text: the output
/// code page becomes UTF-8 while inu runs (decision 42, <see cref="Utf8ConsoleOutput"/>).
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsConsole
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableVirtualTerminalProcessing = 0x0004;
    private const uint AsfwAny = unchecked((uint)-1);

    public static bool TryEnableVirtualTerminal()
    {
        var handle = GetStdHandle(StdOutputHandle);
        if (handle == 0 || handle == -1 || !GetConsoleMode(handle, out var mode))
        {
            return false;
        }

        return (mode & EnableVirtualTerminalProcessing) != 0
            || SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
    }

    /// <summary>
    /// Windows lets a process bring its window to the front only when the foreground process lets
    /// it. inu runs in the foreground console, so before handing an id to a running INU it passes
    /// that on; otherwise INU's taskbar button flashes instead. Failing is harmless: the entry still opens.
    /// </summary>
    public static void LetAnyWindowComeToTheFront() => AllowSetForegroundWindow(AsfwAny);

    /// <summary>Switches the console to UTF-8 while inu runs, when stdout or stderr is the console (decision 42).</summary>
    public static Utf8ConsoleOutput? UseUtf8Output() =>
        Utf8ConsoleOutput.Begin(
            IsConsole(StdOutputHandle) || IsConsole(StdErrorHandle),
            GetConsoleOutputCP,
            codePage => SetConsoleOutputCP(codePage));

    /// <summary>A handle is a console, not a file or a pipe, when the console will tell us its mode.</summary>
    private static bool IsConsole(int stdHandle)
    {
        var handle = GetStdHandle(stdHandle);
        return handle != 0 && handle != -1 && GetConsoleMode(handle, out _);
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleOutputCP(uint codePage);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int stdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint consoleHandle, out uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint consoleHandle, uint mode);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
