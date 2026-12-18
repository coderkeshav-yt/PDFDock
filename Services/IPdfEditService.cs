namespace PDFDock.Services;

/// <summary>
/// Manages session working copies, PDFsharp page editing, and atomic temp-file-first saves.
/// </summary>
public interface IPdfEditService : IDisposable
{
    /// <summary>
    /// Creates an unlocked temporary working copy of the source PDF so the original file is never locked.
    /// </summary>
    Task<string> CreateWorkingCopyAsync(string sourceFilePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a working copy file from the session temp folder.
    /// </summary>
    void ReleaseWorkingCopy(string? workingFilePath);

    /// <summary>
    /// Rotates a single page in the working PDF by deltaDegrees (e.g. -90 or +90).
    /// </summary>
    Task RotatePageAsync(string workingFilePath, int pageIndex, int deltaDegrees, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a single page from the working PDF. Throws if it is the last remaining page.
    /// </summary>
    Task DeletePageAsync(string workingFilePath, int pageIndex, CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends all pages from another PDF file to the end of the working PDF.
    /// </summary>
    Task<int> MergePdfAsync(string workingFilePath, string fileToAppendPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Safely writes the working PDF to a temporary file first, flushes to disk, and replaces the target only on success.
    /// </summary>
    Task SaveAtomicAsync(string workingFilePath, string destinationPath, CancellationToken cancellationToken = default);
}
