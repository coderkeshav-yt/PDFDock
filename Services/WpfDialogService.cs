using System.Windows;
using Microsoft.Win32;

namespace PDFDock.Services;

/// <summary>
/// WPF implementation of <see cref="IDialogService"/> using standard Windows 11 native dialogs.
/// </summary>
public sealed class WpfDialogService : IDialogService
{
    private const string PdfFilter = "PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*";

    public string? ShowOpenPdfDialog(string title = "Open PDF")
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = PdfFilter,
            CheckFileExists = true,
            Multiselect = false
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true
            ? dialog.FileName
            : null;
    }

    public IReadOnlyList<string> ShowOpenMultiplePdfsDialog(string title = "Select PDFs to Combine")
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = PdfFilter,
            CheckFileExists = true,
            Multiselect = true
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true
            ? dialog.FileNames
            : [];
    }

    public string? ShowSavePdfDialog(string? defaultFileName = null, string title = "Save PDF As")
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = PdfFilter,
            DefaultExt = ".pdf",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = string.IsNullOrWhiteSpace(defaultFileName) ? "Document.pdf" : defaultFileName
        };

        return dialog.ShowDialog(Application.Current?.MainWindow) == true
            ? dialog.FileName
            : null;
    }

    public bool Confirm(string message, string title)
    {
        MessageBoxResult result = MessageBox.Show(
            GetOwnerWindow(),
            message,
            title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    public UnsavedChangesChoice ConfirmUnsavedChanges(string documentName)
    {
        MessageBoxResult result = MessageBox.Show(
            GetOwnerWindow(),
            $"Do you want to save changes to \"{documentName}\"?",
            "Unsaved Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Yes);

        return result switch
        {
            MessageBoxResult.Yes => UnsavedChangesChoice.Save,
            MessageBoxResult.No => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel
        };
    }

    public void ShowError(string message, string title = "PDFDock Error")
    {
        MessageBox.Show(
            GetOwnerWindow(),
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    public void ShowInfo(string message, string title = "PDFDock")
    {
        MessageBox.Show(
            GetOwnerWindow(),
            message,
            title,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static Window? GetOwnerWindow()
    {
        Window? mainWindow = Application.Current?.MainWindow;
        return mainWindow is { IsVisible: true } ? mainWindow : null;
    }
}
