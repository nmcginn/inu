using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>A status's colour: green for 2xx, blue for 3xx, amber for 4xx, red for 5xx and failures.</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    private static readonly IBrush Success = new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x4F));
    private static readonly IBrush Redirect = new SolidColorBrush(Color.FromRgb(0x2F, 0x7D, 0xD1));
    private static readonly IBrush ClientError = new SolidColorBrush(Color.FromRgb(0xC7, 0x7C, 0x02));
    private static readonly IBrush Failure = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        StatusKind.Success => Success,
        StatusKind.Redirect => Redirect,
        StatusKind.ClientError => ClientError,
        _ => Failure,
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
