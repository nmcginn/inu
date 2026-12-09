using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Inu.App.ViewModels;

namespace Inu.App.Views;

/// <summary>
/// Colours text by what it says, from the palette (<c>Themes/Palette.axaml</c>, decision 119), so the
/// colour follows the theme as it changes. A converter returns a brush once and keeps it when the
/// theme changes; these bind the element to the palette's resource instead.
/// </summary>
internal static class Tint
{
    /// <summary>A response's status: its text colour, and on a <see cref="Border"/> the pill behind it too.</summary>
    public static readonly AttachedProperty<StatusKind?> StatusProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, StatusKind?>("Status", typeof(Tint));

    /// <summary>A request's method: GET, POST, PUT, PATCH, and DELETE have their own colours, any other its own one. <c>null</c> leaves the text as it was.</summary>
    public static readonly AttachedProperty<string?> MethodProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, string?>("Method", typeof(Tint));

    static Tint()
    {
        StatusProperty.Changed.AddClassHandler<StyledElement>((element, e) =>
        {
            var kind = e.GetNewValue<StatusKind?>();
            var key = kind is { } k ? StatusKey(k) : null;
            Apply(element, TextElement.ForegroundProperty, key);
            if (element is Border)
            {
                Apply(element, Border.BackgroundProperty, key is null ? null : key + "Background");
            }
        });
        MethodProperty.Changed.AddClassHandler<StyledElement>((element, e) =>
            Apply(element, TextElement.ForegroundProperty, e.GetNewValue<string?>() is { } method ? MethodKey(method) : null));
    }

    public static StatusKind? GetStatus(StyledElement element) => element.GetValue(StatusProperty);

    public static void SetStatus(StyledElement element, StatusKind? value) => element.SetValue(StatusProperty, value);

    public static string? GetMethod(StyledElement element) => element.GetValue(MethodProperty);

    public static void SetMethod(StyledElement element, string? value) => element.SetValue(MethodProperty, value);

    /// <summary>The palette's key for a status's colour; its pill's is the same with <c>Background</c> after it.</summary>
    internal static string StatusKey(StatusKind kind) => kind switch
    {
        StatusKind.Success => "InuStatusSuccess",
        StatusKind.Redirect => "InuStatusRedirect",
        StatusKind.ClientError => "InuStatusClientError",
        _ => "InuStatusFailure",
    };

    /// <summary>The palette's key for a method's colour. Methods are case-sensitive on the wire, but <c>get</c> still reads as a GET.</summary>
    internal static string MethodKey(string method) => method.ToUpperInvariant() switch
    {
        "GET" => "InuMethodGet",
        "POST" => "InuMethodPost",
        "PUT" => "InuMethodPut",
        "PATCH" => "InuMethodPatch",
        "DELETE" => "InuMethodDelete",
        _ => "InuMethodOther",
    };

    private static void Apply(StyledElement element, AvaloniaProperty property, string? key)
    {
        if (key is null)
        {
            element.ClearValue(property);
            return;
        }

        // Replaces the binding a recycled row had for its previous item.
        element.Bind(property, element.GetResourceObservable(key));
    }
}
