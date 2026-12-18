using System.Collections.Concurrent;
using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PDFDock.Services;

/// <summary>
/// Performs PDF manipulations via PDFsharp 6.2.4 using isolated temp copies and atomic file replacement.
/// Guarantees zero persistent file locks on user PDFs.
/// </summary>
public sealed class PdfEditService : IPdfEditService
{
    private readonly string _sessionDirectory;
    private readonly ConcurrentDictionary<string, byte> _trackedTempFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _editLock = new(1, 1);
    private bool _disposed;

    public PdfEditService()
    {
        _sessionDirectory = Path.Combine(
            Path.GetTempPath(),
            "PDFDock",
            "Sessions",
            Environment.ProcessId.ToString());
        Directory.CreateDirectory(_sessionDirectory);
    }

    public async Task<string> CreateWorkingCopyAsync(
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);

        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("The selected PDF file could not be found.", sourceFilePath);
        }

        string workingPath = CreateSessionFilePath();

        await _editLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                using (var sourceStream = new FileStream(
                    sourceFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite))
                using (var workingStream = new FileStream(
                    workingPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None))
                {
                    sourceStream.CopyTo(workingStream);
                    workingStream.Flush(flushToDisk: true);
                }

                // Validate readability with PDFsharp before accepting the document.
                using var validationStream = new FileStream(
                    workingPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);
                using var doc = PdfReader.Open(validationStream, PdfDocumentOpenMode.Import);
                if (doc.PageCount <= 0)
                {
                    throw new InvalidDataException("The PDF document contains no pages.");
                }
            }, cancellationToken).ConfigureAwait(false);

            _trackedTempFiles.TryAdd(workingPath, 0);
            return workingPath;
        }
        catch
        {
            TryDeleteFile(workingPath);
            throw;
        }
        finally
        {
            _editLock.Release();
        }
    }

    public void ReleaseWorkingCopy(string? workingFilePath)
    {
        if (string.IsNullOrWhiteSpace(workingFilePath))
        {
            return;
        }

        _trackedTempFiles.TryRemove(workingFilePath, out _);
        TryDeleteFile(workingFilePath);
    }

    public async Task RotatePageAsync(
        string workingFilePath,
        int pageIndex,
        int deltaDegrees,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFilePath);

        await _editLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string tempOutputPath = CreateSessionFilePath();

                try
                {
                    using (var inputStream = new FileStream(
                        workingFilePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read))
                    using (var document = PdfReader.Open(inputStream, PdfDocumentOpenMode.Modify))
                    {
                        if (pageIndex < 0 || pageIndex >= document.PageCount)
                        {
                            throw new ArgumentOutOfRangeException(nameof(pageIndex));
                        }

                        PdfPage page = document.Pages[pageIndex];
                        int normalizedRotation = ((page.Rotate + deltaDegrees) % 360 + 360) % 360;
                        page.Rotate = normalizedRotation;

                        using var outputStream = new FileStream(
                            tempOutputPath,
                            FileMode.Create,
                            FileAccess.Write,
                            FileShare.None);
                        document.Save(outputStream, closeStream: false);
                        outputStream.Flush(flushToDisk: true);
                    }

                    File.Move(tempOutputPath, workingFilePath, overwrite: true);
                }
                catch
                {
                    TryDeleteFile(tempOutputPath);
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _editLock.Release();
        }
    }

    public async Task DeletePageAsync(
        string workingFilePath,
        int pageIndex,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFilePath);

        await _editLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string tempOutputPath = CreateSessionFilePath();

                try
                {
                    using (var inputStream = new FileStream(
                        workingFilePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read))
                    using (var sourceDoc = PdfReader.Open(inputStream, PdfDocumentOpenMode.Import))
                    {
                        if (sourceDoc.PageCount <= 1)
                        {
                            throw new InvalidOperationException("Cannot delete the last remaining page of a PDF document.");
                        }

                        if (pageIndex < 0 || pageIndex >= sourceDoc.PageCount)
                        {
                            throw new ArgumentOutOfRangeException(nameof(pageIndex));
                        }

                        using var outputDoc = new PdfDocument();
                        CopyDocumentMetadata(sourceDoc, outputDoc);

                        for (int i = 0; i < sourceDoc.PageCount; i++)
                        {
                            if (i != pageIndex)
                            {
                                outputDoc.AddPage(sourceDoc.Pages[i]);
                            }
                        }

                        using var outputStream = new FileStream(
                            tempOutputPath,
                            FileMode.Create,
                            FileAccess.Write,
                            FileShare.None);
                        outputDoc.Save(outputStream, closeStream: false);
                        outputStream.Flush(flushToDisk: true);
                    }

                    File.Move(tempOutputPath, workingFilePath, overwrite: true);
                }
                catch
                {
                    TryDeleteFile(tempOutputPath);
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _editLock.Release();
        }
    }

    public async Task<int> MergePdfAsync(
        string workingFilePath,
        string fileToAppendPath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileToAppendPath);

        if (!File.Exists(fileToAppendPath))
        {
            throw new FileNotFoundException("The PDF file to append could not be found.", fileToAppendPath);
        }

        await _editLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string tempOutputPath = CreateSessionFilePath();

                try
                {
                    int appendedPageCount;

                    using (var baseStream = new FileStream(
                        workingFilePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read))
                    using (var appendStream = new FileStream(
                        fileToAppendPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite))
                    using (var baseDoc = PdfReader.Open(baseStream, PdfDocumentOpenMode.Import))
                    using (var appendDoc = PdfReader.Open(appendStream, PdfDocumentOpenMode.Import))
                    using (var outputDoc = new PdfDocument())
                    {
                        CopyDocumentMetadata(baseDoc, outputDoc);

                        for (int i = 0; i < baseDoc.PageCount; i++)
                        {
                            outputDoc.AddPage(baseDoc.Pages[i]);
                        }

                        appendedPageCount = appendDoc.PageCount;
                        for (int i = 0; i < appendDoc.PageCount; i++)
                        {
                            outputDoc.AddPage(appendDoc.Pages[i]);
                        }

                        using var outputStream = new FileStream(
                            tempOutputPath,
                            FileMode.Create,
                            FileAccess.Write,
                            FileShare.None);
                        outputDoc.Save(outputStream, closeStream: false);
                        outputStream.Flush(flushToDisk: true);
                    }

                    File.Move(tempOutputPath, workingFilePath, overwrite: true);
                    return appendedPageCount;
                }
                catch
                {
                    TryDeleteFile(tempOutputPath);
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _editLock.Release();
        }
    }

    public async Task SaveAtomicAsync(
        string workingFilePath,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string destinationDir = Path.GetDirectoryName(destinationPath)
            ?? throw new InvalidOperationException("Destination path must include a directory.");
        Directory.CreateDirectory(destinationDir);

        string tempDestPath = Path.Combine(
            destinationDir,
            $".~pdfdock_{Guid.NewGuid():N}.tmp");

        await _editLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                using (var sourceStream = new FileStream(
                    workingFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read))
                using (var tempStream = new FileStream(
                    tempDestPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None))
                {
                    sourceStream.CopyTo(tempStream);
                    tempStream.Flush(flushToDisk: true);
                }

                if (File.Exists(destinationPath))
                {
                    File.Replace(
                        tempDestPath,
                        destinationPath,
                        destinationBackupFileName: null,
                        ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempDestPath, destinationPath, overwrite: false);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFile(tempDestPath);
            _editLock.Release();
        }
    }

    private static void CopyDocumentMetadata(PdfDocument source, PdfDocument target)
    {
        target.Info.Title = source.Info.Title;
        target.Info.Author = source.Info.Author;
        target.Info.Subject = source.Info.Subject;
        target.Info.Keywords = source.Info.Keywords;
        target.PageLayout = source.PageLayout;
        target.PageMode = source.PageMode;
    }

    private string CreateSessionFilePath()
    {
        Directory.CreateDirectory(_sessionDirectory);
        return Path.Combine(_sessionDirectory, $"{Guid.NewGuid():N}.pdf");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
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

        foreach (string tempFile in _trackedTempFiles.Keys)
        {
            TryDeleteFile(tempFile);
        }
        _trackedTempFiles.Clear();

        try
        {
            if (Directory.Exists(_sessionDirectory) && !Directory.EnumerateFileSystemEntries(_sessionDirectory).Any())
            {
                Directory.Delete(_sessionDirectory, recursive: false);
            }
        }
        catch
        {
            // Ignore cleanup failure if directory is not empty or locked externally.
        }

        _editLock.Dispose();
    }
}
