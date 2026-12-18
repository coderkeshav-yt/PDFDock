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

    public string RelativeTimeText
    {
        get
        {
            TimeSpan age = DateTime.UtcNow - LastOpenedUtc;
            if (age.TotalMinutes < 2)
            {
                return "Just now";
            }

            if (age.TotalHours < 1)
            {
                return $"{(int)age.TotalMinutes}m ago";
            }

            if (age.TotalDays < 1)
            {
                return $"{(int)age.TotalHours}h ago";
            }

            if (age.TotalDays < 7)
            {
                return $"{(int)age.TotalDays}d ago";
            }

            return LastOpenedUtc.ToLocalTime().ToString("MMM d");
        }
    }
}
