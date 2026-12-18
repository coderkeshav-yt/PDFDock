using System.Drawing;
using System.Windows.Media.Imaging;

namespace PDFDock.Services;

/// <summary>
/// Renders PDF pages and thumbnails using PDFium (via PDFtoImage) into frozen WPF BitmapSource objects.
/// </summary>
public interface IPdfRenderService : IDisposable
{
    /// <summary>
    /// Reads all page dimensions (in PDF points at 72 DPI) for the specified PDF file.
    /// </summary>
    Task<IReadOnlyList<SizeF>> GetPageSizesAsync(string pdfFilePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders a single page at the specified DPI into a frozen WPF BitmapSource, using an internal LRU cache.
    /// </summary>
    Task<BitmapSource> RenderPageAsync(
        string pdfFilePath,
        int pageIndex,
        int dpi,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renders a lightweight thumbnail for the specified page at the target pixel width.
    /// </summary>
    Task<BitmapSource> RenderThumbnailAsync(
        string pdfFilePath,
        int pageIndex,
        int targetWidth = 140,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears all cached rendered page bitmaps. Must be called when the document changes or is edited.
    /// </summary>
    void ClearCache();
}
