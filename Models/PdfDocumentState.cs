using System.Drawing;

namespace PDFDock.Models;

/// <summary>
/// Holds metadata for the currently open PDF session.
/// </summary>
public sealed class PdfDocumentState
{
    /// <summary>Path to the original user file on disk, or null if unsaved/untitled.</summary>
    public string? OriginalFilePath { get; set; }

    /// <summary>Path to the isolated working copy in the temp directory.</summary>
    public required string WorkingFilePath { get; init; }

    /// <summary>Total number of pages in the working document.</summary>
    public int PageCount { get; set; }

    /// <summary>Cached page dimensions in PDF points (72 DPI) per 0-based page index.</summary>
    public IReadOnlyList<SizeF> PageSizes { get; set; } = [];

    /// <summary>True if edits have been made since the last load or save.</summary>
    public bool HasUnsavedChanges { get; set; }

    /// <summary>Friendly filename for display in the title bar and status bar.</summary>
    public string DisplayName =>
        string.IsNullOrWhiteSpace(OriginalFilePath)
            ? "Untitled.pdf"
            : System.IO.Path.GetFileName(OriginalFilePath);
}
