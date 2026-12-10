using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Inu.Core.Collections;

namespace Inu.App.Views;

/// <summary>A struck-through line for a header that isn't sent: replaced lower down, turned off, or left out.</summary>
public sealed class StrikeConverter : IValueConverter
{
    public static StrikeConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? TextDecorations.Strikethrough : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Says where a read-only header comes from, and whether it is sent (decision 105).</summary>
public sealed class InheritedHintConverter : IValueConverter
{
    public static InheritedHintConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        InheritedHeader { Enabled: false, From: var from } when from == Core.ProductInfo.Name => "Not sent: the request's omitHeaders setting leaves it out, as Bruno does. A header of your own with this name is sent.",
        InheritedHeader { From: var from } when from == Core.ProductInfo.Name => "INU adds this, as curl would (decision 83). A header of your own with this name replaces it.",
        InheritedHeader { Replaced: true } header => $"From {header.From}. A header of the same name lower down is sent instead.",
        InheritedHeader { Enabled: false } header => $"From {header.From}, and turned off there, so it isn't sent.",
        InheritedHeader header => $"From {header.From}. Change it there; a header of your own with this name replaces it.",
        _ => null,
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
