using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using EventTriage.Core.Models;

namespace EventTriage.App.Converters;

/// <summary>StatusColor? to the theme's red/amber/green brush; null gives a transparent brush (no dot).</summary>
public sealed class StatusBrushConverter : IValueConverter
{
    public static readonly StatusBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            StatusColor.Red => "Status.Red",
            StatusColor.Amber => "Status.Amber",
            StatusColor.Green => "Status.Green",
            _ => parameter as string,
        };
        return key is not null && Application.Current?.TryFindResource(key) is Brush b ? b : Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Collapsed when true, visible when false.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public static readonly InverseBoolToVisibilityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
