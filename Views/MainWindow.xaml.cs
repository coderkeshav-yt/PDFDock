using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PDFDock.Models;
using PDFDock.ViewModels;

namespace PDFDock.Views;

/// <summary>
/// Interaction logic for MainWindow.xaml.
/// Handles UI-specific events (drag-and-drop, Ctrl+Wheel zoom, viewport sizing, lazy thumbnail realization, and close confirmation).
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _isCloseConfirmed;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.ScrollThumbnailIntoViewRequested += OnScrollThumbnailIntoViewRequested;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        _viewModel.UpdateViewportMetrics(PdfScrollViewer.ViewportWidth, dpi.DpiScaleX);
    }

    private void OnScrollThumbnailIntoViewRequested(int pageIndex)
    {
        if (pageIndex >= 0 && pageIndex < ThumbnailListBox.Items.Count)
        {
            object item = ThumbnailListBox.Items[pageIndex];
            ThumbnailListBox.ScrollIntoView(item);
        }
    }

    private async void ThumbnailItem_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PageThumbnailItem item })
        {
            await _viewModel.EnsureThumbnailLoadedAsync(item);
        }
    }

    private void PdfScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double width = PdfScrollViewer.ViewportWidth > 0 ? PdfScrollViewer.ViewportWidth : e.NewSize.Width;
        _viewModel.UpdateViewportMetrics(width, dpi.DpiScaleX);
    }

    private void PdfScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            _viewModel.AdjustZoomByWheel(e.Delta);
            e.Handled = true;
        }
    }

    private void PageJumpBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_viewModel.JumpToPageCommand.CanExecute(null))
            {
                _viewModel.JumpToPageCommand.Execute(null);
            }
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PageJumpBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_viewModel.HasDocument && _viewModel.JumpToPageCommand.CanExecute(null))
        {
            _viewModel.JumpToPageCommand.Execute(null);
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (TryGetFirstDroppedPdfPath(e.Data, out _))
        {
            e.Effects = DragDropEffects.Copy;
            DragDropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            DragDropOverlay.Visibility = Visibility.Collapsed;
        }

        e.Handled = true;
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;

        if (TryGetFirstDroppedPdfPath(e.Data, out string? pdfPath) && pdfPath is not null)
        {
            e.Handled = true;
            await _viewModel.OpenFileFromPathAsync(pdfPath);
        }
    }

    private static bool TryGetFirstDroppedPdfPath(IDataObject data, out string? pdfPath)
    {
        pdfPath = null;
        if (!data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            string candidate = files[0];
            if (File.Exists(candidate) &&
                string.Equals(Path.GetExtension(candidate), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                pdfPath = candidate;
                return true;
            }
        }

        return false;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_isCloseConfirmed)
        {
            base.OnClosing(e);
            return;
        }

        if (_viewModel.HasUnsavedChanges)
        {
            e.Cancel = true;
            bool canClose = await _viewModel.ConfirmCanDiscardOrSaveAsync();
            if (canClose)
            {
                _isCloseConfirmed = true;
                Close();
            }
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.ScrollThumbnailIntoViewRequested -= OnScrollThumbnailIntoViewRequested;
        Loaded -= OnLoaded;
        base.OnClosed(e);
    }
}
