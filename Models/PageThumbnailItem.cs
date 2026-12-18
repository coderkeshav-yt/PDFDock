using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PDFDock.Models;

/// <summary>
/// Represents a single page entry in the left thumbnail sidebar.
/// Thumbnails are lazy-loaded on demand to keep memory bounded for large PDFs.
/// </summary>
public partial class PageThumbnailItem : ObservableObject
{
    public PageThumbnailItem(int pageIndex)
    {
        PageIndex = pageIndex;
        PageNumber = pageIndex + 1;
    }

    /// <summary>Zero-based page index.</summary>
    public int PageIndex { get; }

    /// <summary>One-based page number displayed in the UI.</summary>
    public int PageNumber { get; }

    [ObservableProperty]
    private BitmapSource? _thumbnail;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isSelected;
}
