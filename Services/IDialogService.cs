namespace PDFDock.Services;

/// <summary>
/// Result from an unsaved-changes prompt before discarding or closing a document.
/// </summary>
public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel
}

/// <summary>
/// UI-agnostic dialog abstraction for ViewModels.
/// </summary>
public interface IDialogService
{
    string? ShowOpenPdfDialog(string title = "Open PDF");
    IReadOnlyList<string> ShowOpenMultiplePdfsDialog(string title = "Select PDFs to Combine");
    string? ShowSavePdfDialog(string? defaultFileName = null, string title = "Save PDF As");
    bool Confirm(string message, string title);
    UnsavedChangesChoice ConfirmUnsavedChanges(string documentName);
    void ShowError(string message, string title = "PDFDock Error");
    void ShowInfo(string message, string title = "PDFDock");
}
