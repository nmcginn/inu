using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Inu.App;

/// <summary>Opens a web address in the system browser (M32: a link in a schema's description). Tests record what would open.</summary>
public interface IWebBrowser
{
    /// <summary>Called on the UI thread, only when the user clicked a link; never on INU's own initiative.</summary>
    Task OpenAsync(Uri address);
}

/// <summary>The platform's own browser, through the main window's launcher.</summary>
public sealed class SystemWebBrowser : IWebBrowser
{
    public async Task OpenAsync(Uri address)
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (TopLevel.GetTopLevel(window) is { } top)
        {
            await top.Launcher.LaunchUriAsync(address).ConfigureAwait(true);
        }
    }
}
