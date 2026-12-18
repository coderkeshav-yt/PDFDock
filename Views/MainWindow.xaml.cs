using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        Icon = CreateAppIcon();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.ScrollThumbnailIntoViewRequested += OnScrollThumbnailIntoViewRequested;
        _viewModel.ThemeChanged += OnThemeChanged;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyTitleBarTheme(_viewModel.IsDarkTheme);
    }

    private void OnThemeChanged(bool isDark)
    {
        ApplyTitleBarTheme(isDark);
    }

    private void ApplyTitleBarTheme(bool isDark)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int useDark = isDark ? 1 : 0;
        const int DwmwaUseImmersiveDarkMode = 20;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
    }

    private static BitmapSource CreateAppIcon()
    {
        const int size = 64;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(59, 130, 246),
                Color.FromRgb(29, 78, 216),
                45);
            dc.DrawRoundedRectangle(bgBrush, null, new Rect(2, 2, 60, 60), 14, 14);

            var docGeo = Geometry.Parse("M36,14 L22,14 C19.8,14 18,15.8 18,18 L18,46 C18,48.2 19.8,50 22,50 L42,50 C44.2,50 46,48.2 46,46 L46,24 Z M35,25 L35,16.5 L43.5,25 Z");
            dc.DrawGeometry(Brushes.White, null, docGeo);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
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
        _viewModel.ThemeChanged -= OnThemeChanged;
        SourceInitialized -= OnSourceInitialized;
        Loaded -= OnLoaded;
        base.OnClosed(e);
    }
}
