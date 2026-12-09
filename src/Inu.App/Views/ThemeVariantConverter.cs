using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Styling;
using Inu.Core.Settings;

namespace Inu.App.Views;

/// <summary>The theme setting as the window's requested variant: the system's (Default), light, or dark.</summary>
internal sealed class ThemeVariantConverter : IValueConverter
{
    public static ThemeVariantConverter Instance { get; } = new();

    public static ThemeVariant For(ThemePreference theme) => theme switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        For(value is ThemePreference theme ? theme : ThemePreference.System);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
