using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Inu.App.ViewModels;
using Inu.Core.Curl;

namespace Inu.App.Views;

/// <summary>
/// Puts the keyboard in the command as the panel opens, with a curl command already on the
/// clipboard put there to open; keeps a paste too large to show out of the text box (decision 68),
/// and opens on Ctrl+Enter (Cmd+Enter on macOS), as a tab sends.
/// </summary>
public sealed partial class PasteCurlView : UserControl
{
    private PasteCurlViewModel? _offered;
    private PasteCurlViewModel? _watched;

    public PasteCurlView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Start();
        // Before the text box's own paste, which would lay the whole text out first.
        PasteCurlText.AddHandler(KeyDownEvent, OnTextKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnOpenKey, RoutingStrategies.Tunnel);
    }

    /// <summary>The command box's height when the window has room for it, as it has always been.</summary>
    private const double CommandHeight = 220;

    /// <summary>The least it gives way to in a short window: about four lines.</summary>
    private const double CommandMinHeight = 72;

    /// <summary>
    /// In a window too short for the whole panel, the command box gives way, so the Quoting list
    /// and the buttons stay inside the window (M36). Nothing else in the panel changes height with
    /// it, so this settles in one more pass.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (!double.IsInfinity(availableSize.Height) && PasteCurlText.IsVisible)
        {
            PasteCurlPanel.Measure(availableSize.WithHeight(double.PositiveInfinity));
            var rest = PasteCurlPanel.DesiredSize.Height - PasteCurlText.Height;
            var fits = Math.Clamp(availableSize.Height - rest, CommandMinHeight, CommandHeight);
            if (Math.Abs(fits - PasteCurlText.Height) > 0.5)
            {
                PasteCurlText.Height = fits;
            }
        }

        return base.MeasureOverride(availableSize);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Start();
    }

    private void Start()
    {
        if (DataContext is not PasteCurlViewModel panel || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        if (_watched != panel)
        {
            _watched = panel;
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PasteCurlViewModel.HasKeptCommand) && DataContext == panel)
                {
                    // The text box goes as a large paste is kept, and with it the keyboard: it moves to
                    // Open, so Ctrl+Enter and Enter still open, or back to the text box when it's cleared.
                    Dispatcher.UIThread.Post(() => (panel.HasKeptCommand ? (Control)PasteCurlOpen : PasteCurlText).Focus(), DispatcherPriority.Loaded);
                }
            };
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (PasteCurlText.IsEffectivelyVisible)
                {
                    PasteCurlText.Focus();
                }
            },
            DispatcherPriority.Loaded);

        if (_offered != panel && top.Clipboard is { } clipboard)
        {
            _offered = panel;
            UiWork.Start(() => OfferClipboardAsync(panel, clipboard));
        }
    }

    /// <summary>The clipboard's text, when it's a curl command and nothing has been typed yet: opening it is then one key.</summary>
    private async Task OfferClipboardAsync(PasteCurlViewModel panel, IClipboard clipboard)
    {
        var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (!CurlPaste.LooksLikeCurl(text) || panel.Text.Length > 0 || panel.HasKeptCommand)
        {
            return;
        }

        if (!panel.KeepIfTooLargeToShow(text!, 0, 0))
        {
            panel.Text = text!;
            PasteCurlText.SelectAll();
        }
    }

    private void OnOpenKey(object? sender, KeyEventArgs e)
    {
        var command = this.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (e.Key == Key.Enter && e.KeyModifiers == command && DataContext is PasteCurlViewModel panel)
        {
            e.Handled = true;
            if (panel.OpenCommand.CanExecute(null))
            {
                panel.OpenCommand.Execute(null);
            }
        }
    }

    /// <summary>Pastes through the view-model, which keeps a command too large to show out of the text box.</summary>
    private void OnTextKeyDown(object? sender, KeyEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        var gestures = this.GetPlatformSettings()?.HotkeyConfiguration.Paste;
        if (DataContext is not PasteCurlViewModel panel || top?.Clipboard is not { } clipboard || gestures is null || !gestures.Any(g => g.Matches(e)))
        {
            return;
        }

        e.Handled = true;
        UiWork.Start(() => PasteAsync(panel, clipboard));
    }

    private async Task PasteAsync(PasteCurlViewModel panel, IClipboard clipboard)
    {
        var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var start = Math.Min(PasteCurlText.SelectionStart, PasteCurlText.SelectionEnd);
        var length = Math.Abs(PasteCurlText.SelectionEnd - PasteCurlText.SelectionStart);
        if (!panel.KeepIfTooLargeToShow(text, start, length))
        {
            var current = panel.Text;
            start = Math.Clamp(start, 0, current.Length);
            length = Math.Clamp(length, 0, current.Length - start);
            panel.Text = string.Concat(current.AsSpan(0, start), text, current.AsSpan(start + length));
            PasteCurlText.SelectionStart = PasteCurlText.SelectionEnd = PasteCurlText.CaretIndex = start + text.Length;
        }
    }
}
