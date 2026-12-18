using System.IO;

namespace PDFDock.Models;

/// <summary>
/// Represents a recently opened PDF entry displayed on the Welcome screen.
/// </summary>
public sealed class RecentFileItem
{
    public required string FilePath { get; init; }
    public DateTime LastOpenedUtc { get; init; }

    public string FileName => Path.GetFileName(FilePath);
    public string DirectoryPath => Path.GetDirectoryName(FilePath) ?? string.Empty;
}
