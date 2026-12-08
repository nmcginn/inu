using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Inu.Cli.Tests;

/// <summary>
/// A real Windows console that a test can type into and read the screen of: a pseudoconsole
/// (ConPTY), the same machinery Windows Terminal hosts shells on. The process started on it sees a
/// console on stdin, stdout, and stderr; what it draws arrives on <see cref="Output"/> as UTF-8 text
/// with VT sequences, and a 0x03 written to the input is Ctrl+C, delivered to every process on the
/// console as a keyboard Ctrl+C would be.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class WindowsPseudoConsole : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const int StartfUseStdHandles = 0x00000100;
    private const nint ProcThreadAttributePseudoConsole = 0x00020016;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly nint _pseudoConsole;
    private readonly SafeFileHandle _process;
    private readonly FileStream _input;
    private readonly Thread _reader;
    private readonly StringBuilder _output = new();
    private readonly Lock _gate = new();

    private WindowsPseudoConsole(nint pseudoConsole, SafeFileHandle process, FileStream input, FileStream output)
    {
        _pseudoConsole = pseudoConsole;
        _process = process;
        _input = input;
        // ConPTY blocks the program once its output pipe is full, so it is drained all the time.
        _reader = new Thread(() =>
        {
            using var reader = new StreamReader(output, new UTF8Encoding(false));
            var buffer = new char[4096];
            int read;
            while ((read = reader.Read(buffer)) > 0)
            {
                lock (_gate)
                {
                    _output.Append(buffer, 0, read);
                }
            }
        })
        { IsBackground = true, Name = "pseudoconsole output" };
        _reader.Start();
    }

    /// <summary>Everything drawn so far, VT sequences included.</summary>
    public string Output
    {
        get
        {
            lock (_gate)
            {
                return _output.ToString();
            }
        }
    }

    /// <summary>What a person would read on the screen: <see cref="Output"/> without its VT sequences.</summary>
    public string Text => StripVt(Output);

    /// <summary>Starts <paramref name="commandLine"/> on a new 200-column pseudoconsole, with exactly <paramref name="environment"/>.</summary>
    public static WindowsPseudoConsole Start(string commandLine, IReadOnlyDictionary<string, string> environment)
    {
        Check(CreatePipe(out var inputRead, out var inputWrite, 0, 0));
        Check(CreatePipe(out var outputRead, out var outputWrite, 0, 0));
        var size = (uint)(200 | (50 << 16));
        var result = CreatePseudoConsole(size, inputRead.DangerousGetHandle(), outputWrite.DangerousGetHandle(), 0, out var pseudoConsole);
        if (result != 0)
        {
            throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{result:X8}");
        }

        // The pseudoconsole holds its own copies of its ends of the pipes.
        inputRead.Dispose();
        outputWrite.Dispose();

        nint attributeSize = 0;
        _ = InitializeProcThreadAttributeList(0, 1, 0, ref attributeSize);
        var attributes = Marshal.AllocHGlobal(attributeSize);
        var commandBuffer = Marshal.StringToHGlobalUni(commandLine);
        var environmentBlock = Marshal.StringToHGlobalUni(EnvironmentBlock(environment));
        try
        {
            Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref attributeSize));
            Check(UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributePseudoConsole, pseudoConsole, nint.Size, 0, 0));

            var startup = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    Cb = Marshal.SizeOf<StartupInfoEx>(),
                    // With no handles given, the child doesn't inherit the test host's redirected
                    // stdio and takes the pseudoconsole's instead.
                    Flags = StartfUseStdHandles,
                },
                AttributeList = attributes,
            };
            Check(CreateProcessW(0, commandBuffer, 0, 0, false, ExtendedStartupInfoPresent | CreateUnicodeEnvironment, environmentBlock, 0, ref startup, out var info));
            CloseHandle(info.Thread);
            return new WindowsPseudoConsole(
                pseudoConsole,
                new SafeFileHandle(info.Process, ownsHandle: true),
                new FileStream(inputWrite, FileAccess.Write, 1),
                new FileStream(outputRead, FileAccess.Read, 1));
        }
        finally
        {
            DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(commandBuffer);
            Marshal.FreeHGlobal(environmentBlock);
        }
    }

    /// <summary>Presses Ctrl+C on the console's keyboard.</summary>
    public void PressCtrlC()
    {
        _input.Write([0x03]);
        _input.Flush();
    }

    /// <summary>Waits until the screen's text contains <paramref name="text"/>, or fails with what it does show.</summary>
    public async Task WaitForTextAsync(string text, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!Text.Contains(text, StringComparison.Ordinal))
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"The console never showed '{text}' in {timeout.TotalSeconds} s. It shows:\n{Text}");
            }

            await Task.Delay(20, cancellationToken);
        }
    }

    /// <summary>Waits for the process started on the console to exit, and returns its exit code.</summary>
    public async Task<int> WaitForExitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (WaitForSingleObject(_process.DangerousGetHandle(), 0) != 0)
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"The process on the console didn't exit in {timeout.TotalSeconds} s. The console shows:\n{Text}");
            }

            await Task.Delay(20, cancellationToken);
        }

        Check(GetExitCodeProcess(_process.DangerousGetHandle(), out var exitCode));
        return (int)exitCode;
    }

    public void Dispose()
    {
        if (WaitForSingleObject(_process.DangerousGetHandle(), 0) != 0)
        {
            TerminateProcess(_process.DangerousGetHandle(), 1);
            _ = WaitForSingleObject(_process.DangerousGetHandle(), Infinite);
        }

        _input.Dispose();
        // Closing the pseudoconsole ends its output, which lets the reader finish; before Windows 11
        // it waits for that output to be read, which the reader is doing.
        ClosePseudoConsole(_pseudoConsole);
        _reader.Join(TimeSpan.FromSeconds(10));
        _process.Dispose();
    }

    /// <summary>
    /// Text without CSI (colours, cursor moves, erasing), OSC (titles), or other escapes. ConPTY
    /// draws a run of spaces as a cursor-forward move, so those become the spaces they stand for.
    /// </summary>
    internal static string StripVt(string output)
    {
        var spaced = CursorForward().Replace(output, m => new string(' ', m.Groups[1].Length == 0 ? 1 : int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)));
        return VtSequence().Replace(spaced, "");
    }

    [GeneratedRegex(@"\x1b\[([0-9]*)C")]
    private static partial Regex CursorForward();

    [GeneratedRegex(@"\x1b(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(\x07|\x1b\\)|[()][0-9A-Za-z]|[=>78])")]
    private static partial Regex VtSequence();

    /// <summary>CreateProcess's environment block: NAME=value entries, sorted, each ended by a NUL, then one more NUL.</summary>
    private static string EnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var block = new StringBuilder();
        foreach (var (name, value) in environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    private static void Check(bool succeeded)
    {
        if (!succeeded)
        {
            throw new InvalidOperationException($"A Windows console call failed: error {Marshal.GetLastPInvokeError()}.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Cb;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePipe(out SafeFileHandle readPipe, out SafeFileHandle writePipe, nint pipeAttributes, int size);

    [LibraryImport("kernel32.dll")]
    private static partial int CreatePseudoConsole(uint size, nint input, nint output, uint flags, out nint pseudoConsole);

    [LibraryImport("kernel32.dll")]
    private static partial void ClosePseudoConsole(nint pseudoConsole);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint attributeList, int attributeCount, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint attributeList, uint flags, nint attribute, nint value, nint size, nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint attributeList);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(
        nint applicationName,
        nint commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        nint environment,
        nint currentDirectory,
        ref StartupInfoEx startupInfo,
        out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
