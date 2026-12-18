using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PDFDock.Views.Controls;

public enum ColorPickerIconMode
{
    Text,
    Fill,
    Highlight
}

/// <summary>
/// Pro color palette popup picker with curated swatches, 2D HSV spectrum, Hue bar, and Hex input.
/// </summary>
public partial class ColorPalettePicker : UserControl
{
    public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
        nameof(SelectedColor),
        typeof(Color),
        typeof(ColorPalettePicker),
        new PropertyMetadata(Color.FromRgb(17, 24, 39), OnSelectedColorPropertyChanged));

    public static readonly DependencyProperty IconModeProperty = DependencyProperty.Register(
        nameof(IconMode),
        typeof(ColorPickerIconMode),
        typeof(ColorPalettePicker),
        new PropertyMetadata(ColorPickerIconMode.Text, OnVisualPropertyChanged));

    public static readonly DependencyProperty AllowTransparentProperty = DependencyProperty.Register(
        nameof(AllowTransparent),
        typeof(bool),
        typeof(ColorPalettePicker),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty ToolTipTextProperty = DependencyProperty.Register(
        nameof(ToolTipText),
        typeof(string),
        typeof(ColorPalettePicker),
        new PropertyMetadata("Choose Color"));

    public static readonly DependencyProperty ColorPickedCommandProperty = DependencyProperty.Register(
        nameof(ColorPickedCommand),
        typeof(ICommand),
        typeof(ColorPalettePicker),
        new PropertyMetadata(null));

    private static readonly string[] TextAndGeneralPalette =
    [
        "#0F172A", "#334155", "#64748B", "#94A3B8", "#CBD5E1", "#FFFFFF",
        "#991B1B", "#DC2626", "#EA580C", "#D97706", "#CA8A04", "#65A30D",
        "#166534", "#16A34A", "#0D9488", "#0284C7", "#2563EB", "#4F46E5",
        "#7C3AED", "#9333EA", "#C026D3", "#DB2777", "#E11D48", "#78350F"
    ];

    private static readonly string[] PastelFillPalette =
    [
        "#FFFFFF", "#F8FAFC", "#F1F5F9", "#FEF2F2", "#FFF7ED", "#FEF9C3",
        "#ECFDF5", "#F0FDF4", "#ECFEFF", "#EFF6FF", "#EEF2FF", "#FAF5FF",
        "#FCE7F3", "#FEE2E2", "#FFEDD5", "#FEF08A", "#BBF7D0", "#BAE6FD"
    ];

    private static readonly string[] HighlightPalette =
    [
        "#FACC15", "#FDE047", "#4ADE80", "#34D399", "#38BDF8", "#60A5FA",
        "#A78BFA", "#F472B6", "#FB7185", "#FB923C", "#FBBF24", "#A3E635"
    ];

    private double _hue;
    private double _saturation = 1.0;
    private double _value = 1.0;
    private bool _isDraggingSv;
    private bool _isDraggingHue;

    public ColorPalettePicker()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            UpdateVisualMode();
            UpdateSelectedColorVisuals(SelectedColor);
            RebuildSwatchButtons();
        };
    }

    public Color SelectedColor
    {
        get => (Color)GetValue(SelectedColorProperty);
        set => SetValue(SelectedColorProperty, value);
    }

    public ColorPickerIconMode IconMode
    {
        get => (ColorPickerIconMode)GetValue(IconModeProperty);
        set => SetValue(IconModeProperty, value);
    }

    public bool AllowTransparent
    {
        get => (bool)GetValue(AllowTransparentProperty);
        set => SetValue(AllowTransparentProperty, value);
    }

    public string ToolTipText
    {
        get => (string)GetValue(ToolTipTextProperty);
        set => SetValue(ToolTipTextProperty, value);
    }

    public ICommand? ColorPickedCommand
    {
        get => (ICommand?)GetValue(ColorPickedCommandProperty);
        set => SetValue(ColorPickedCommandProperty, value);
    }

    private static void OnSelectedColorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPalettePicker picker)
        {
            picker.UpdateSelectedColorVisuals((Color)e.NewValue);
        }
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorPalettePicker picker)
        {
            picker.UpdateVisualMode();
            picker.RebuildSwatchButtons();
        }
    }

    private void TriggerButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectedColorVisuals(SelectedColor);
        RebuildSwatchButtons();
        PalettePopup.IsOpen = !PalettePopup.IsOpen;
    }

    private void UpdateVisualMode()
    {
        TextIconPanel.Visibility = IconMode == ColorPickerIconMode.Text ? Visibility.Visible : Visibility.Collapsed;
        FillIconPanel.Visibility = IconMode == ColorPickerIconMode.Fill ? Visibility.Visible : Visibility.Collapsed;
        HighlightIconPanel.Visibility = IconMode == ColorPickerIconMode.Highlight ? Visibility.Visible : Visibility.Collapsed;
        QuickFillRow.Visibility = AllowTransparent ? Visibility.Visible : Visibility.Collapsed;

        PopupTitleText.Text = IconMode switch
        {
            ColorPickerIconMode.Fill => "BOX FILL PALETTE",
            ColorPickerIconMode.Highlight => "HIGHLIGHT PALETTE",
            _ => "TEXT COLOR PALETTE"
        };
    }

    private void UpdateSelectedColorVisuals(Color color)
    {
        if (IconMode == ColorPickerIconMode.Text)
        {
            TextColorBar.Background = new SolidColorBrush(color);
        }
        else if (IconMode == ColorPickerIconMode.Fill)
        {
            bool isTransparent = color.A == 0;
            FillSwatchPreview.Background = isTransparent ? Brushes.Transparent : new SolidColorBrush(color);
            FillTransparentSlash.Visibility = isTransparent ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            HighlightColorBar.Background = new SolidColorBrush(color);
        }

        Color opaqueForEditor = color.A == 0 ? Color.FromRgb(255, 255, 255) : Color.FromRgb(color.R, color.G, color.B);
        (_hue, _saturation, _value) = RgbToHsv(opaqueForEditor);
        UpdateHsvEditorVisuals(opaqueForEditor);
    }

    private void RebuildSwatchButtons()
    {
        SwatchesGrid.Children.Clear();
        string[] palette = IconMode switch
        {
            ColorPickerIconMode.Fill => PastelFillPalette,
            ColorPickerIconMode.Highlight => HighlightPalette,
            _ => TextAndGeneralPalette
        };

        foreach (string hex in palette)
        {
            Color swatchColor = (Color)ColorConverter.ConvertFromString(hex);
            bool isSelected = SelectedColor.A > 0 &&
                              SelectedColor.R == swatchColor.R &&
                              SelectedColor.G == swatchColor.G &&
                              SelectedColor.B == swatchColor.B;

            var innerDot = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(swatchColor),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = isSelected
                    ? new SolidColorBrush(Color.FromRgb(37, 99, 235))
                    : new SolidColorBrush(Color.FromArgb(64, 148, 163, 184))
            };

            var btn = new Button
            {
                Content = innerDot,
                Tag = hex,
                Margin = new Thickness(3),
                Padding = new Thickness(2),
                Focusable = false,
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = hex
            };

            btn.Click += (_, _) => CommitColorHex(hex);
            SwatchesGrid.Children.Add(btn);
        }
    }

    private void TransparentButton_Click(object sender, RoutedEventArgs e) => CommitColorHex("Transparent");

    private void WhiteoutButton_Click(object sender, RoutedEventArgs e) => CommitColorHex("#FFFFFF");

    private void ApplyCustomButton_Click(object sender, RoutedEventArgs e)
    {
        string text = HexTextBox.Text.Trim();
        if (!text.StartsWith('#'))
        {
            text = "#" + text;
        }

        try
        {
            var parsed = (Color)ColorConverter.ConvertFromString(text);
            CommitColorHex($"#{parsed.R:X2}{parsed.G:X2}{parsed.B:X2}");
        }
        catch
        {
            Color current = HsvToRgb(_hue, _saturation, _value);
            CommitColorHex($"#{current.R:X2}{current.G:X2}{current.B:X2}");
        }
    }

    private void HexTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyCustomButton_Click(sender, e);
            e.Handled = true;
        }
    }

    private void CommitColorHex(string hex)
    {
        if (string.Equals(hex, "Transparent", StringComparison.OrdinalIgnoreCase))
        {
            SelectedColor = Colors.Transparent;
        }
        else
        {
            SelectedColor = (Color)ColorConverter.ConvertFromString(hex);
        }

        if (ColorPickedCommand?.CanExecute(hex) == true)
        {
            ColorPickedCommand.Execute(hex);
        }

        PalettePopup.IsOpen = false;
    }

    private void SvSquare_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSv = true;
        SvSquare.CaptureMouse();
        UpdateSvFromPoint(e.GetPosition(SvSquare));
        e.Handled = true;
    }

    private void SvSquare_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingSv)
        {
            UpdateSvFromPoint(e.GetPosition(SvSquare));
        }
    }

    private void SvSquare_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingSv)
        {
            _isDraggingSv = false;
            SvSquare.ReleaseMouseCapture();
        }
    }

    private void HueBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingHue = true;
        HueBar.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(HueBar));
        e.Handled = true;
    }

    private void HueBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingHue)
        {
            UpdateHueFromPoint(e.GetPosition(HueBar));
        }
    }

    private void HueBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingHue)
        {
            _isDraggingHue = false;
            HueBar.ReleaseMouseCapture();
        }
    }

    private void UpdateSvFromPoint(Point p)
    {
        double w = Math.Max(1, SvSquare.ActualWidth);
        double h = Math.Max(1, SvSquare.ActualHeight);
        _saturation = Math.Clamp(p.X / w, 0.0, 1.0);
        _value = Math.Clamp(1.0 - p.Y / h, 0.0, 1.0);

        Color rgb = HsvToRgb(_hue, _saturation, _value);
        UpdateHsvEditorVisuals(rgb);
    }

    private void UpdateHueFromPoint(Point p)
    {
        double w = Math.Max(1, HueBar.ActualWidth);
        _hue = Math.Clamp(p.X / w, 0.0, 0.9999) * 360.0;

        Color rgb = HsvToRgb(_hue, _saturation, _value);
        UpdateHsvEditorVisuals(rgb);
    }

    private void UpdateHsvEditorVisuals(Color currentRgb)
    {
        SvHueBackground.Background = new SolidColorBrush(HsvToRgb(_hue, 1.0, 1.0));
        CustomPreviewSwatch.Background = new SolidColorBrush(currentRgb);
        HexTextBox.Text = $"#{currentRgb.R:X2}{currentRgb.G:X2}{currentRgb.B:X2}";

        double svW = SvSquare.ActualWidth > 0 ? SvSquare.ActualWidth : SvSquare.Width;
        double svH = SvSquare.ActualHeight > 0 ? SvSquare.ActualHeight : SvSquare.Height;
        Canvas.SetLeft(SvThumb, Math.Clamp(_saturation * svW - 6, -4, svW - 8));
        Canvas.SetTop(SvThumb, Math.Clamp((1.0 - _value) * svH - 6, -4, svH - 8));

        double hueW = HueBar.ActualWidth > 0 ? HueBar.ActualWidth : HueBar.Width;
        Canvas.SetLeft(HueThumb, Math.Clamp((_hue / 360.0) * hueW - 4, 0, hueW - 8));
    }

    private static Color HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;

        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }

    private static (double H, double S, double V) RgbToHsv(Color c)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        double h = 0;
        if (delta > 1e-6)
        {
            if (Math.Abs(max - r) < 1e-6)
            {
                h = 60 * (((g - b) / delta) % 6);
            }
            else if (Math.Abs(max - g) < 1e-6)
            {
                h = 60 * (((b - r) / delta) + 2);
            }
            else
            {
                h = 60 * (((r - g) / delta) + 4);
            }
        }

        if (h < 0)
        {
            h += 360;
        }

        double s = max <= 1e-6 ? 0 : delta / max;
        return (h, s, max);
    }
}
