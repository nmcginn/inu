namespace Inu.Cli;

/// <summary>
/// Decision 42: inu writes UTF-8, but a Windows console shows bytes in its output code page, which
/// is 437 or 1252 on most machines, so non-ASCII text arrives as mojibake. While inu runs on a
/// console it switches that code page to UTF-8, and puts the original back when it exits, because
/// the code page belongs to the console and the shell that launched inu goes on using it.
/// </summary>
internal sealed class Utf8ConsoleOutput : IDisposable
{
    public const uint Utf8CodePage = 65001;

    private readonly Func<uint, bool> _setCodePage;
    private readonly uint _original;
    private int _restored;

    private Utf8ConsoleOutput(Func<uint, bool> setCodePage, uint original)
    {
        _setCodePage = setCodePage;
        _original = original;
    }

    /// <summary>
    /// Switches the console to UTF-8 when stdout or stderr is attached to it (both share the
    /// console's one output code page) and it isn't UTF-8 already. <c>null</c> when there was
    /// nothing to change, or the console refused.
    /// </summary>
    public static Utf8ConsoleOutput? Begin(bool writesToConsole, Func<uint> getCodePage, Func<uint, bool> setCodePage)
    {
        ArgumentNullException.ThrowIfNull(getCodePage);
        ArgumentNullException.ThrowIfNull(setCodePage);
        if (!writesToConsole)
        {
            return null;
        }

        var original = getCodePage();
        // 0 is GetConsoleOutputCP's failure value: no code page to restore, so leave it alone.
        if (original is 0 or Utf8CodePage || !setCodePage(Utf8CodePage))
        {
            return null;
        }

        return new Utf8ConsoleOutput(setCodePage, original);
    }

    /// <summary>Puts the original code page back. Safe to call more than once, from any thread (a second Ctrl+C calls it).</summary>
    public void Restore()
    {
        if (Interlocked.Exchange(ref _restored, 1) == 0)
        {
            _setCodePage(_original);
        }
    }

    public void Dispose() => Restore();
}
