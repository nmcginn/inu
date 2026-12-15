using Avalonia;
using Avalonia.Controls;
using Inu.App.Themes;
using Inu.Core.Settings;

namespace Inu.App.Views;

/// <summary>
/// The density setting on a window (decision 150). The application's resources are Comfortable
/// (Fluent's normal density and INU's Comfortable.axaml); a window set to Compact holds a
/// <see cref="CompactDensity"/> in its own resources, over them. Everything INU and Fluent size by
/// density reads it with DynamicResource, so putting the dictionary in or taking it out changes
/// every open tab, panel, and flyout at once, and nothing else. Set on the window, not the
/// application, for the reason the theme is (decision 119): the headless tests share one application.
/// </summary>
public static class WindowDensity
{
    /// <summary>The window's density. Its default is the application's, Comfortable, so binding Compact applies it at once.</summary>
    public static readonly AttachedProperty<DensityPreference> DensityProperty =
        AvaloniaProperty.RegisterAttached<Window, DensityPreference>("Density", typeof(WindowDensity), DensityPreference.Comfortable);

    static WindowDensity()
    {
        DensityProperty.Changed.AddClassHandler<Window>((window, change) => Apply(window, change.GetNewValue<DensityPreference>()));
    }

    public static DensityPreference GetDensity(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return window.GetValue(DensityProperty);
    }

    public static void SetDensity(Window window, DensityPreference value)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SetValue(DensityProperty, value);
    }

    private static void Apply(Window window, DensityPreference density)
    {
        var merged = window.Resources.MergedDictionaries;
        var compact = merged.OfType<CompactDensity>().FirstOrDefault();
        if (density == DensityPreference.Compact && compact is null)
        {
            merged.Add(new CompactDensity());
        }
        else if (density == DensityPreference.Comfortable && compact is not null)
        {
            merged.Remove(compact);
        }
    }
}
