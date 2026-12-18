using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace PDFDock.Views.Converters;

/// <summary>
/// Converts a normalized coordinate [0..1] and current displayed page dimension into WPF pixels.
/// </summary>
public sealed class NormalizedToPixelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is double normalized &&
            values[1] is double dimension)
        {
            return normalized * dimension;
        }

        return 0.0;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// Converts PDF font size (points at 72 DPI) and current ZoomFactor into WPF DIP font size.
/// </summary>
public sealed class PointsToScreenFontSizeConverter : IMultiValueConverter
{
    private const double PointsToDip = 96.0 / 72.0;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is double fontSizePoints &&
            values[1] is double zoomFactor)
        {
            return Math.Max(4.0, fontSizePoints * PointsToDip * zoomFactor);
        }

        return 14.0;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}

/// <summary>
/// Converts a Color into a SolidColorBrush, optionally applying an opacity from ConverterParameter.
/// </summary>
public sealed class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Color color)
        {
            if (parameter is string opacityStr &&
                double.TryParse(opacityStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double opacity))
            {
                byte alpha = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0, 255);
                color = Color.FromArgb(alpha, color.R, color.G, color.B);
            }

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        return Brushes.Transparent;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
