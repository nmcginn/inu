using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Inu.Cli;

/// <summary>
/// Windows consoles print ANSI colour codes as text unless virtual-terminal processing is on.
/// Windows Terminal turns it on; the classic console host doesn't, so inu asks for it and prints
/// without colour if the console says no.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsConsole
{
    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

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

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int stdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint consoleHandle, out uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint consoleHandle, uint mode);
}
