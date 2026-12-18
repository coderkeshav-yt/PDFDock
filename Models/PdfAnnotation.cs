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
/// Editable, draggable text overlay annotation.
/// </summary>
public partial class TextAnnotationItem : PdfAnnotationItem
{
    public TextAnnotationItem(
        int pageIndex,
        double normalizedX,
        double normalizedY,
        string text,
        double fontSizePoints,
        Color color)
        : base(pageIndex, normalizedX, normalizedY, color)
    {
        _text = text;
        _fontSizePoints = fontSizePoints;
    }

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private double _fontSizePoints;

    [ObservableProperty]
    private bool _isEditing;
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
