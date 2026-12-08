using AvaloniaEdit;

namespace Inu.App.Views;

/// <summary>How INU's body editors are configured, in one place.</summary>
internal static class EditorSetup
{
    /// <summary>
    /// Turns off link detection: AvaloniaEdit runs a regular expression over every line it lays out
    /// to find URLs and e-mail addresses, and a click on one would open the browser, which a
    /// request tool has no reason to do.
    /// </summary>
    public static void Configure(TextEditor editor)
    {
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
    }
}
