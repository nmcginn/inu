using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Inu.App.Themes;

/// <summary>Compact.axaml, made anew for each window that chooses it (a dictionary has one owner).</summary>
public sealed partial class CompactDensity : ResourceDictionary
{
    public CompactDensity() => AvaloniaXamlLoader.Load(this);
}
