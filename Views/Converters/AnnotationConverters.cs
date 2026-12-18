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
/// Converts an optional normalized width [0..1] and page pixel width into WPF Width (or Auto/NaN if null).
/// </summary>
public sealed class NullableNormalizedWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is double normalizedWidth &&
            values[1] is double pageWidth &&
            normalizedWidth > 0)
        {
            return Math.Max(24.0, normalizedWidth * pageWidth);
        }

        return double.NaN;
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
/// Computes scaled box padding matching PDFsharp's 4pt padding when a background fill is enabled.
/// </summary>
public sealed class ZoomedTextBoxPaddingConverter : IMultiValueConverter
{
    private const double PointsToDip = 96.0 / 72.0;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is Color bgColor &&
            values[1] is double zoomFactor &&
            bgColor.A > 0)
        {
            double pad = 4.0 * PointsToDip * zoomFactor;
            return new Thickness(pad);
        }

        return new Thickness(0);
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

public sealed class BoolToFontWeightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? FontWeights.Bold : FontWeights.Normal;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToFontStyleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? FontStyles.Italic : FontStyles.Normal;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class BoolToUnderlineConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? TextDecorations.Underline : null!;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class NullableWidthToWrapConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double w && w > 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
