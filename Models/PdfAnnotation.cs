using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFDock.Models;

/// <summary>
/// Active interaction mode on the PDF overlay canvas.
/// </summary>
public enum EditorTool
{
    Select,
    AddText,
    Highlight
}

/// <summary>
/// Base class for interactive overlay annotations stored in normalized [0..1] visual page coordinates.
/// </summary>
public abstract partial class PdfAnnotationItem : ObservableObject
{
    protected PdfAnnotationItem(int pageIndex, double normalizedX, double normalizedY, Color color)
    {
        Id = Guid.NewGuid();
        PageIndex = pageIndex;
        _normalizedX = normalizedX;
        _normalizedY = normalizedY;
        _color = color;
    }

    public Guid Id { get; }

    [ObservableProperty]
    private int _pageIndex;

    [ObservableProperty]
    private double _normalizedX;

    [ObservableProperty]
    private double _normalizedY;

    [ObservableProperty]
    private Color _color;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// Rich editable, draggable, and horizontally resizable text overlay annotation.
/// </summary>
public partial class TextAnnotationItem : PdfAnnotationItem
{
    public TextAnnotationItem(
        int pageIndex,
        double normalizedX,
        double normalizedY,
        string text,
        double fontSizePoints,
        Color color,
        string fontFamilyName = "Arial",
        bool isBold = false,
        bool isItalic = false,
        bool isUnderline = false,
        TextAlignment textAlignment = TextAlignment.Left,
        Color? backgroundColor = null,
        double opacity = 1.0,
        double? normalizedBoxWidth = null)
        : base(pageIndex, normalizedX, normalizedY, color)
    {
        _text = text;
        _fontSizePoints = fontSizePoints;
        _fontFamilyName = fontFamilyName;
        _isBold = isBold;
        _isItalic = isItalic;
        _isUnderline = isUnderline;
        _textAlignment = textAlignment;
        _backgroundColor = backgroundColor ?? Colors.Transparent;
        _opacity = Math.Clamp(opacity, 0.2, 1.0);
        _normalizedBoxWidth = normalizedBoxWidth;
    }

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private double _fontSizePoints;

    [ObservableProperty]
    private string _fontFamilyName;

    [ObservableProperty]
    private bool _isBold;

    [ObservableProperty]
    private bool _isItalic;

    [ObservableProperty]
    private bool _isUnderline;

    [ObservableProperty]
    private TextAlignment _textAlignment;

    [ObservableProperty]
    private Color _backgroundColor;

    [ObservableProperty]
    private double _opacity;

    /// <summary>
    /// Optional fixed normalized width [0..1] for word-wrapped paragraphs; null auto-sizes horizontally.
    /// </summary>
    [ObservableProperty]
    private double? _normalizedBoxWidth;

    [ObservableProperty]
    private bool _isEditing;

    public TextAnnotationItem CloneForDuplicate(double offsetNormX = 0.02, double offsetNormY = 0.02)
    {
        double maxX = NormalizedBoxWidth is { } w ? Math.Max(0.0, 1.0 - w) : 0.92;
        return new TextAnnotationItem(
            PageIndex,
            Math.Clamp(NormalizedX + offsetNormX, 0.0, maxX),
            Math.Clamp(NormalizedY + offsetNormY, 0.0, 0.92),
            Text,
            FontSizePoints,
            Color,
            FontFamilyName,
            IsBold,
            IsItalic,
            IsUnderline,
            TextAlignment,
            BackgroundColor,
            Opacity,
            NormalizedBoxWidth);
    }
}

/// <summary>
/// Semi-transparent rectangular highlight annotation.
/// </summary>
public partial class HighlightAnnotationItem : PdfAnnotationItem
{
    public HighlightAnnotationItem(
        int pageIndex,
        double normalizedX,
        double normalizedY,
        double normalizedWidth,
        double normalizedHeight,
        Color color)
        : base(pageIndex, normalizedX, normalizedY, color)
    {
        _normalizedWidth = normalizedWidth;
        _normalizedHeight = normalizedHeight;
    }

    [ObservableProperty]
    private double _normalizedWidth;

    [ObservableProperty]
    private double _normalizedHeight;
}
