using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    private Canvas? _annotationCanvas;
    private bool _isDrawingHighlight;
    private Point _highlightStartPx;

    private PdfAnnotationItem? _draggedAnnotation;
    private Point _dragStartMousePx;
    private double _dragStartNormX;
    private double _dragStartNormY;

    private TextAnnotationItem? _activeEditingItem;
    private string _editingInitialText = string.Empty;
    private double? _resizeInitialNormWidth;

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

    private void AnnotationCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        _annotationCanvas = sender as Canvas;
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.ActualWidth <= 0 || canvas.ActualHeight <= 0)
        {
            return;
        }

        _annotationCanvas = canvas;
        Point pos = e.GetPosition(canvas);

        if (_viewModel.ActiveTool == EditorTool.AddText)
        {
            double nx = Math.Clamp(pos.X / canvas.ActualWidth, 0.0, 0.94);
            double ny = Math.Clamp(pos.Y / canvas.ActualHeight, 0.0, 0.94);
            _viewModel.CreateTextAnnotation(nx, ny);
            e.Handled = true;
            return;
        }

        if (_viewModel.ActiveTool == EditorTool.Highlight)
        {
            _isDrawingHighlight = true;
            _highlightStartPx = ClampPointToCanvas(pos, canvas);

            Color c = _viewModel.ActiveHighlightColor;
            HighlightPreviewRect.Fill = new SolidColorBrush(Color.FromArgb(100, c.R, c.G, c.B));
            HighlightPreviewRect.Stroke = new SolidColorBrush(c);
            Canvas.SetLeft(HighlightPreviewRect, _highlightStartPx.X);
            Canvas.SetTop(HighlightPreviewRect, _highlightStartPx.Y);
            HighlightPreviewRect.Width = 0;
            HighlightPreviewRect.Height = 0;
            HighlightPreviewRect.Visibility = Visibility.Visible;

            canvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        _viewModel.SelectAnnotation(null);
        Keyboard.ClearFocus();
    }

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDrawingHighlight || sender is not Canvas canvas)
        {
            return;
        }

        Point current = ClampPointToCanvas(e.GetPosition(canvas), canvas);
        double left = Math.Min(_highlightStartPx.X, current.X);
        double top = Math.Min(_highlightStartPx.Y, current.Y);
        double width = Math.Abs(current.X - _highlightStartPx.X);
        double height = Math.Abs(current.Y - _highlightStartPx.Y);

        Canvas.SetLeft(HighlightPreviewRect, left);
        Canvas.SetTop(HighlightPreviewRect, top);
        HighlightPreviewRect.Width = width;
        HighlightPreviewRect.Height = height;
    }

    private async void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDrawingHighlight || sender is not Canvas canvas)
        {
            return;
        }

        _isDrawingHighlight = false;
        canvas.ReleaseMouseCapture();
        HighlightPreviewRect.Visibility = Visibility.Collapsed;

        Point end = ClampPointToCanvas(e.GetPosition(canvas), canvas);
        double left = Math.Min(_highlightStartPx.X, end.X);
        double top = Math.Min(_highlightStartPx.Y, end.Y);
        double width = Math.Abs(end.X - _highlightStartPx.X);
        double height = Math.Abs(end.Y - _highlightStartPx.Y);

        if (width >= 6 && height >= 6 && canvas.ActualWidth > 0 && canvas.ActualHeight > 0)
        {
            await _viewModel.CreateHighlightAnnotationAsync(
                left / canvas.ActualWidth,
                top / canvas.ActualHeight,
                width / canvas.ActualWidth,
                height / canvas.ActualHeight);
        }

        e.Handled = true;
    }

    private void AnnotationItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.ActiveTool != EditorTool.Select)
        {
            return;
        }

        if (sender is not FrameworkElement { DataContext: PdfAnnotationItem item } element)
        {
            return;
        }

        _viewModel.SelectAnnotation(item);

        if (item is TextAnnotationItem textItem)
        {
            if (e.ClickCount == 2)
            {
                _editingInitialText = textItem.Text;
                _activeEditingItem = textItem;
                textItem.IsEditing = true;
                e.Handled = true;
                return;
            }

            if (textItem.IsEditing)
            {
                return;
            }
        }

        if (_annotationCanvas is null)
        {
            return;
        }

        _draggedAnnotation = item;
        _dragStartMousePx = e.GetPosition(_annotationCanvas);
        _dragStartNormX = item.NormalizedX;
        _dragStartNormY = item.NormalizedY;
        element.CaptureMouse();
        e.Handled = true;
    }

    private void AnnotationItem_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedAnnotation is null || _annotationCanvas is null ||
            _annotationCanvas.ActualWidth <= 0 || _annotationCanvas.ActualHeight <= 0)
        {
            return;
        }

        Point current = e.GetPosition(_annotationCanvas);
        double deltaNormX = (current.X - _dragStartMousePx.X) / _annotationCanvas.ActualWidth;
        double deltaNormY = (current.Y - _dragStartMousePx.Y) / _annotationCanvas.ActualHeight;

        double maxX = _draggedAnnotation is HighlightAnnotationItem h1
            ? Math.Max(0.0, 1.0 - h1.NormalizedWidth)
            : 0.98;
        double maxY = _draggedAnnotation is HighlightAnnotationItem h2
            ? Math.Max(0.0, 1.0 - h2.NormalizedHeight)
            : 0.98;

        _draggedAnnotation.NormalizedX = Math.Clamp(_dragStartNormX + deltaNormX, 0.0, maxX);
        _draggedAnnotation.NormalizedY = Math.Clamp(_dragStartNormY + deltaNormY, 0.0, maxY);
    }

    private void AnnotationItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggedAnnotation is null)
        {
            return;
        }

        if (sender is FrameworkElement element)
        {
            element.ReleaseMouseCapture();
        }

        PdfAnnotationItem item = _draggedAnnotation;
        _draggedAnnotation = null;

        _viewModel.CommitAnnotationMove(
            item,
            _dragStartNormX,
            _dragStartNormY,
            item.NormalizedX,
            item.NormalizedY);
        e.Handled = true;
    }

    private void AnnotationTextBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } tb)
        {
            FocusAnnotationTextBox(tb);
        }
    }

    private void AnnotationTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            FocusAnnotationTextBox(tb);
        }
    }

    private void FocusAnnotationTextBox(TextBox tb)
    {
        if (tb.DataContext is TextAnnotationItem textItem)
        {
            _activeEditingItem = textItem;
            _editingInitialText = textItem.Text;
        }

        Dispatcher.BeginInvoke(() =>
        {
            tb.Focus();
            tb.CaretIndex = tb.Text.Length;
        });
    }

    private void AnnotationTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: TextAnnotationItem textItem })
        {
            CommitAndCloseTextEditing(textItem);
        }
    }

    private void CommitAndCloseTextEditing(TextAnnotationItem textItem)
    {
        if (!textItem.IsEditing)
        {
            return;
        }

        textItem.IsEditing = false;
        if (ReferenceEquals(_activeEditingItem, textItem))
        {
            _viewModel.CommitTextEdit(textItem, _editingInitialText, textItem.Text);
            _activeEditingItem = null;
        }
    }

    private void TextResizeThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is Thumb { DataContext: TextAnnotationItem textItem })
        {
            _resizeInitialNormWidth = textItem.NormalizedBoxWidth;
            _viewModel.SelectAnnotation(textItem);
            e.Handled = true;
        }
    }

    private void TextResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { DataContext: TextAnnotationItem textItem } ||
            _annotationCanvas is null ||
            _annotationCanvas.ActualWidth <= 0)
        {
            return;
        }

        double mouseX = Mouse.GetPosition(_annotationCanvas).X;
        double leftPx = textItem.NormalizedX * _annotationCanvas.ActualWidth;
        double newWidthPx = Math.Max(36.0, mouseX - leftPx);
        double maxNormWidth = Math.Max(0.06, 1.0 - textItem.NormalizedX);
        textItem.NormalizedBoxWidth = Math.Clamp(newWidthPx / _annotationCanvas.ActualWidth, 0.06, maxNormWidth);
        e.Handled = true;
    }

    private void TextResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is Thumb { DataContext: TextAnnotationItem textItem })
        {
            _viewModel.CommitTextBoxResize(textItem, _resizeInitialNormWidth, textItem.NormalizedBoxWidth);
            _resizeInitialNormWidth = null;
            e.Handled = true;
        }
    }

    private static Point ClampPointToCanvas(Point p, Canvas canvas)
    {
        return new Point(
            Math.Clamp(p.X, 0, canvas.ActualWidth),
            Math.Clamp(p.Y, 0, canvas.ActualHeight));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox focusedBox)
        {
            if (focusedBox.DataContext is TextAnnotationItem editingItem)
            {
                bool isCtrlEnter = e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                if (e.Key == Key.Escape || isCtrlEnter)
                {
                    CommitAndCloseTextEditing(editingItem);
                    Keyboard.ClearFocus();
                    e.Handled = true;
                    return;
                }
            }

            base.OnPreviewKeyDown(e);
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (e.Key == Key.Z)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    if (_viewModel.RedoCommand.CanExecute(null))
                    {
                        _viewModel.RedoCommand.Execute(null);
                    }
                }
                else if (_viewModel.UndoCommand.CanExecute(null))
                {
                    _viewModel.UndoCommand.Execute(null);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Y)
            {
                if (_viewModel.RedoCommand.CanExecute(null))
                {
                    _viewModel.RedoCommand.Execute(null);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.D && _viewModel.DuplicateSelectedTextCommand.CanExecute(null))
            {
                _viewModel.DuplicateSelectedTextCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F2 && _viewModel.SelectedAnnotation is TextAnnotationItem selectedText && !selectedText.IsEditing)
        {
            _editingInitialText = selectedText.Text;
            _activeEditingItem = selectedText;
            selectedText.IsEditing = true;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete && _viewModel.DeleteSelectedAnnotationCommand.CanExecute(null))
        {
            _viewModel.DeleteSelectedAnnotationCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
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
