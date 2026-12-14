using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Inu.Core.Bodies;
using Inu.Core.Curl;
using Inu.Core.Storage;

namespace Inu.App.ViewModels;

/// <summary>A choice in the panel's shell list: one shell's quoting, or the one the command's line endings say.</summary>
/// <param name="Dialect"><c>null</c> to tell from the command.</param>
public sealed record ShellChoice(ShellDialect? Dialect, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// "Paste curl" (decision 138): a curl command pasted or typed in, read off the UI thread by Core's
/// <see cref="CurlPaste"/> into the request <c>inu send</c> would send for it, and opened in a new
/// tab. A command that can't be read keeps the panel open, saying why, so it can be fixed in place.
/// </summary>
public sealed partial class PasteCurlViewModel : ObservableObject
{
    /// <summary>
    /// Above this many characters, or with a line longer than <see cref="EditableLineLimitChars"/>, a
    /// pasted command is kept out of the text box, whose layout of it would stall the window
    /// (decision 68), and read exactly as pasted.
    /// </summary>
    public const int EditableCommandLimitChars = 64 * 1024;

    /// <summary>The longest line the text box takes, as the body editor's (decision 68).</summary>
    public const int EditableLineLimitChars = RequestTabViewModel.EditableLineLimitChars;

    private readonly IFileSystem _files;
    private readonly Func<PastedCurl, Task> _opened;
    private readonly Action<PasteCurlViewModel> _closed;
    private CancellationTokenSource? _reading;
    private bool _closedOnce;
    private long _keptSizeBytes;
    private ShellDialect _keptDialect;

    /// <param name="files">Where a full path after <c>@</c> is read.</param>
    /// <param name="opened">Opens the command's request in a tab; the panel closes once it has.</param>
    /// <param name="closed">The panel is done, opened or not.</param>
    internal PasteCurlViewModel(IFileSystem files, Func<PastedCurl, Task> opened, Action<PasteCurlViewModel> closed)
    {
        _files = files;
        _opened = opened;
        _closed = closed;
        SelectedShell = Shells[0];
    }

    public static IReadOnlyList<ShellChoice> Shells { get; } =
    [
        new(null, "Tell from the command"),
        new(ShellDialect.Posix, "bash or zsh"),
        new(ShellDialect.PowerShell, "PowerShell"),
        new(ShellDialect.Cmd, "Command Prompt"),
    ];

    /// <summary>The command as typed or pasted into the text box.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyPropertyChangedFor(nameof(ShellHint))]
    public partial string Text { get; set; } = "";

    /// <summary>A command too large for the text box, kept as pasted; it, not <see cref="Text"/>, is read.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyPropertyChangedFor(nameof(HasKeptCommand), nameof(HasEditableCommand), nameof(KeptDescription), nameof(ShellHint))]
    public partial string? KeptCommand { get; private set; }

    public bool HasKeptCommand => KeptCommand is not null;

    public bool HasEditableCommand => KeptCommand is null;

    public string KeptDescription => KeptCommand is not null
        ? $"A {ByteSize.Format(_keptSizeBytes)} command, too large to show here (over {EditableCommandLimitChars.ToString("N0", CultureInfo.CurrentCulture)} characters, or with a line over {EditableLineLimitChars.ToString("N0", CultureInfo.CurrentCulture)}). It is read exactly as pasted."
        : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShellHint))]
    public partial ShellChoice SelectedShell { get; set; }

    /// <summary>Which shell's quoting "Tell from the command" will use, said before it's used.</summary>
    public string ShellHint
    {
        get
        {
            if (SelectedShell.Dialect is not null || (KeptCommand is null && string.IsNullOrWhiteSpace(Text)))
            {
                return "";
            }

            return (KeptCommand is null ? ShellWords.Detect(Text) : _keptDialect) switch
            {
                ShellDialect.PowerShell => "Reads as PowerShell: its lines end in a backtick.",
                ShellDialect.Cmd => "Reads as Command Prompt: it uses ^ as Command Prompt does.",
                _ => "Reads as bash or zsh.",
            };
        }
    }

    /// <summary>Why the command couldn't be opened; the panel stays open so it can be fixed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial bool IsReading { get; private set; }

    private string Command => KeptCommand ?? Text;

    /// <summary>
    /// For a paste into the text box: when replacing <paramref name="length"/> characters at
    /// <paramref name="offset"/> with <paramref name="pasted"/> would leave a command too large to
    /// show, the whole command becomes a kept one without reaching the text box, and this returns
    /// <c>true</c>. Otherwise nothing changes, and the caller pastes as usual.
    /// </summary>
    public bool KeepIfTooLargeToShow(string pasted, int offset, int length)
    {
        ArgumentNullException.ThrowIfNull(pasted);
        if (KeptCommand is not null)
        {
            return false;
        }

        offset = Math.Clamp(offset, 0, Text.Length);
        length = Math.Clamp(length, 0, Text.Length - offset);
        var whole = string.Concat(Text.AsSpan(0, offset), pasted, Text.AsSpan(offset + length));
        if (whole.Length <= EditableCommandLimitChars && !BodyPresenter.HasLineLongerThan(whole, EditableLineLimitChars))
        {
            return false;
        }

        // Worked out once: the kept command can be megabytes, and these are shown, not edited.
        _keptSizeBytes = System.Text.Encoding.UTF8.GetByteCount(whole);
        _keptDialect = ShellWords.Detect(whole);
        KeptCommand = whole;
        Text = "";
        Error = null;
        return true;
    }

    /// <summary>Drops a kept command for an empty text box.</summary>
    [RelayCommand]
    private void ClearKept()
    {
        KeptCommand = null;
        Error = null;
    }

    private bool CanOpen => !IsReading && (KeptCommand is not null || !string.IsNullOrWhiteSpace(Text));

    /// <summary>Reads the command off the UI thread and opens its request in a tab, or says why it can't.</summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        var command = Command;
        var dialect = SelectedShell.Dialect;
        using var reading = new CancellationTokenSource();
        _reading = reading;
        IsReading = true;
        try
        {
            var pasted = await Task.Run(() => CurlPaste.ReadAsync(command, dialect, _files, reading.Token), CancellationToken.None).ConfigureAwait(true);
            if (pasted.Cancelled || _closedOnce)
            {
                return;
            }

            if (pasted.Built is null)
            {
                Error = pasted.Error;
                return;
            }

            Error = null;
            await _opened(pasted).ConfigureAwait(true);
            Close();
        }
        finally
        {
            _reading = null;
            IsReading = false;
        }
    }

    /// <summary>Cancel, or Escape: the panel closes, and a file still being read for it is let go.</summary>
    [RelayCommand]
    private void Close()
    {
        if (_closedOnce)
        {
            return;
        }

        _closedOnce = true;
        _reading?.Cancel();
        _closed(this);
    }
}
