using System.Drawing;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFtoImage;
using SkiaSharp;

namespace PDFDock.Services;

/// <summary>
/// Thread-safe PDFium rendering service with bounded LRU page caching and strict unmanaged resource disposal.
/// </summary>
public sealed class PdfRenderService : IPdfRenderService
{
    private const int MaxCachedPages = 12;

    // PDFium is shared by all document tabs and must be entered serially.
    private static readonly SemaphoreSlim _pdfiumLock = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<(int PageIndex, int Dpi), LinkedListNode<CacheEntry>> _cacheMap = new();
    private readonly LinkedList<CacheEntry> _lruList = new();
    private bool _disposed;

    private sealed record CacheEntry((int PageIndex, int Dpi) Key, BitmapSource Image);

    public async Task<IReadOnlyList<SizeF>> GetPageSizesAsync(
        string pdfFilePath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfFilePath);

        await _pdfiumLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(pdfFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var sizes = Conversion.GetPageSizes(stream, leaveOpen: false);
                return (IReadOnlyList<SizeF>)sizes.ToList();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfiumLock.Release();
        }
    }

    public async Task<BitmapSource> RenderPageAsync(
        string pdfFilePath,
        int pageIndex,
        int dpi,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfFilePath);

        var key = (pageIndex, dpi);
        if (TryGetFromCache(key, out var cached))
        {
            return cached;
        }

        await _pdfiumLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryGetFromCache(key, out cached))
            {
                return cached;
            }

            BitmapSource rendered = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(pdfFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

                var options = new PDFtoImage.RenderOptions(
                    Dpi: dpi,
                    WithAnnotations: true,
                    WithFormFill: true,
                    AntiAliasing: PdfAntiAliasing.All);

                using SKBitmap skBitmap = Conversion.ToImage(
                    stream,
                    page: pageIndex,
                    leaveOpen: false,
                    password: null,
                    options: options);

                return ConvertToFrozenBitmapSource(skBitmap);
            }, cancellationToken).ConfigureAwait(false);

            AddToCache(key, rendered);
            return rendered;
        }
        finally
        {
            _pdfiumLock.Release();
        }
    }

    public async Task<BitmapSource> RenderThumbnailAsync(
        string pdfFilePath,
        int pageIndex,
        int targetWidth = 140,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfFilePath);

        await _pdfiumLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = new FileStream(pdfFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

                var options = new PDFtoImage.RenderOptions(
                    Width: targetWidth,
                    Height: null,
                    WithAnnotations: true,
                    WithFormFill: true,
                    WithAspectRatio: true,
                    AntiAliasing: PdfAntiAliasing.All);

                using SKBitmap skBitmap = Conversion.ToImage(
                    stream,
                    page: pageIndex,
                    leaveOpen: false,
                    password: null,
                    options: options);

                return ConvertToFrozenBitmapSource(skBitmap);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pdfiumLock.Release();
        }
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _lruList.Clear();
        }
    }

    private bool TryGetFromCache((int PageIndex, int Dpi) key, out BitmapSource image)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }

        image = null!;
        return false;
    }

    private void AddToCache((int PageIndex, int Dpi) key, BitmapSource image)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var existingNode))
            {
                _lruList.Remove(existingNode);
                _cacheMap.Remove(key);
            }

            var newNode = new LinkedListNode<CacheEntry>(new CacheEntry(key, image));
            _lruList.AddFirst(newNode);
            _cacheMap[key] = newNode;

            while (_cacheMap.Count > MaxCachedPages && _lruList.Last is not null)
            {
                var oldest = _lruList.Last;
                _lruList.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }
        }
    }

    private static BitmapSource ConvertToFrozenBitmapSource(SKBitmap skBitmap)
    {
        SKBitmap sourceBitmap = skBitmap;
        SKBitmap? convertedBitmap = null;

        try
        {
            if (skBitmap.ColorType != SKColorType.Bgra8888 || skBitmap.AlphaType != SKAlphaType.Premul)
            {
                convertedBitmap = new SKBitmap(
                    skBitmap.Width,
                    skBitmap.Height,
                    SKColorType.Bgra8888,
                    SKAlphaType.Premul);

                if (!skBitmap.CopyTo(convertedBitmap, SKColorType.Bgra8888))
                {
                    using var canvas = new SKCanvas(convertedBitmap);
                    using var skImage = SKImage.FromBitmap(skBitmap);
                    canvas.Clear(SKColors.White);
                    canvas.DrawImage(skImage, 0, 0, SKSamplingOptions.Default);
                }

                sourceBitmap = convertedBitmap;
            }

            int stride = sourceBitmap.RowBytes;
            int bufferSize = stride * sourceBitmap.Height;

            var bitmapSource = BitmapSource.Create(
                sourceBitmap.Width,
                sourceBitmap.Height,
                96,
                96,
                PixelFormats.Pbgra32,
                null,
                sourceBitmap.GetPixels(),
                bufferSize,
                stride);

            bitmapSource.Freeze();
            return bitmapSource;
        }
        finally
        {
            convertedBitmap?.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearCache();
    }
}
