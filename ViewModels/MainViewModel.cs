using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDock.Models;
using PDFDock.Services;

namespace PDFDock.ViewModels;

/// <summary>
/// Main application ViewModel coordinating document lifecycle, page navigation, zoom, lazy thumbnails, and PDF edits.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double ZoomStep = 0.15;
    private const double PointsToDip = 96.0 / 72.0;
    private const int MaxRecentFiles = 6;

    private static readonly string RecentFilesStorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PDFDock",
        "recent.json");

    private readonly IPdfRenderService _renderService;
    private readonly IPdfEditService _editService;
    private readonly IDialogService _dialogService;
    private readonly IUndoRedoService _undoRedoService;

    private readonly List<PdfAnnotationItem> _allAnnotations = [];
    private readonly HashSet<Guid> _uncommittedDraftIds = [];
    private PdfDocumentState? _document;
    private CancellationTokenSource? _pageRenderCts;
    private CancellationTokenSource? _thumbnailBatchCts;
    private double _viewportWidth = 800;
    private double _displayDpiScale = 1.0;
    private bool _suppressThumbnailSelectionNavigation;
    private bool _suppressInspectorSync;
    private int _cleanUndoCount;
    private bool _disposed;

    public MainViewModel(
        IPdfRenderService renderService,
        IPdfEditService editService,
        IDialogService dialogService,
        IUndoRedoService undoRedoService)
    {
        _renderService = renderService;
        _editService = editService;
        _dialogService = dialogService;
        _undoRedoService = undoRedoService;
        _undoRedoService.StateChanged += OnUndoRedoStateChanged;
        LoadRecentFiles();
    }

    public event Action<bool>? ThemeChanged;
    public event Func<string, Task>? OpenInNewTabRequested;
    public event Action<int>? ScrollThumbnailIntoViewRequested;

    public ObservableCollection<PageThumbnailItem> Thumbnails { get; } = [];
    public ObservableCollection<RecentFileItem> RecentFiles { get; } = [];
    public ObservableCollection<PdfAnnotationItem> ActivePageAnnotations { get; } = [];

    public IReadOnlyList<string> AvailableFontFamilies { get; } =
        ["Arial", "Times New Roman", "Courier New", "Verdana"];

    public IReadOnlyList<double> AvailableFontSizes { get; } =
        [8, 10, 12, 14, 16, 18, 20, 24, 28, 36, 48, 72];

    public bool HasRecentFiles => RecentFiles.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    [NotifyPropertyChangedFor(nameof(PageIndicatorText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(JumpToPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomInCommand))]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    [NotifyCanExecuteChangedFor(nameof(FitToWidthCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetZoomCommand))]
    [NotifyCanExecuteChangedFor(nameof(RotateLeftCommand))]
    [NotifyCanExecuteChangedFor(nameof(RotateRightCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCurrentPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(MergePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetToolCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedAnnotationCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateSelectedTextCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    [NotifyCanExecuteChangedFor(nameof(RedoCommand))]
    [NotifyPropertyChangedFor(nameof(IsTextInspectorVisible))]
    [NotifyPropertyChangedFor(nameof(IsHighlightInspectorVisible))]
    private bool _hasDocument;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    private bool _hasUnsavedChanges;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(CombinePdfsCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    [NotifyCanExecuteChangedFor(nameof(RotateLeftCommand))]
    [NotifyCanExecuteChangedFor(nameof(RotateRightCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCurrentPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(MergePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedAnnotationCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateSelectedTextCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    [NotifyCanExecuteChangedFor(nameof(RedoCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Drop a PDF file here or click Open to get started.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPageNumber))]
    [NotifyPropertyChangedFor(nameof(PageIndicatorText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _currentPageIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageIndicatorText))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCurrentPageCommand))]
    private int _pageCount;

    [ObservableProperty]
    private string _jumpToPageText = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomPercentageText))]
    private double _zoomFactor = 1.0;

    [ObservableProperty]
    private bool _isFitToWidth = true;

    [ObservableProperty]
    private double _displayedPageWidth;

    [ObservableProperty]
    private double _displayedPageHeight;

    [ObservableProperty]
    private BitmapSource? _currentPageImage;

    [ObservableProperty]
    private PageThumbnailItem? _selectedThumbnail;

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectTool))]
    [NotifyPropertyChangedFor(nameof(IsAddTextTool))]
    [NotifyPropertyChangedFor(nameof(IsHighlightTool))]
    [NotifyPropertyChangedFor(nameof(IsTextInspectorVisible))]
    [NotifyPropertyChangedFor(nameof(IsHighlightInspectorVisible))]
    private EditorTool _activeTool = EditorTool.Select;

    [ObservableProperty]
    private Color _activeTextColor = Color.FromRgb(17, 24, 39);

    [ObservableProperty]
    private Color _activeHighlightColor = Color.FromRgb(250, 204, 21);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFontSizeDisplay))]
    private double _activeFontSize = 14;

    public string ActiveFontSizeDisplay => $"{Math.Round(ActiveFontSize)} pt";

    [ObservableProperty]
    private string _activeFontFamily = "Arial";

    [ObservableProperty]
    private bool _activeIsBold;

    [ObservableProperty]
    private bool _activeIsItalic;

    [ObservableProperty]
    private bool _activeIsUnderline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAlignLeft))]
    [NotifyPropertyChangedFor(nameof(IsAlignCenter))]
    [NotifyPropertyChangedFor(nameof(IsAlignRight))]
    private TextAlignment _activeTextAlignment = TextAlignment.Left;

    [ObservableProperty]
    private Color _activeTextBackgroundColor = Colors.Transparent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextOpacityPercentageText))]
    private double _activeTextOpacity = 1.0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedAnnotationCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateSelectedTextCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelectedTextAnnotation))]
    [NotifyPropertyChangedFor(nameof(IsTextInspectorVisible))]
    [NotifyPropertyChangedFor(nameof(IsHighlightInspectorVisible))]
    private PdfAnnotationItem? _selectedAnnotation;

    public bool IsSelectTool => ActiveTool == EditorTool.Select;
    public bool IsAddTextTool => ActiveTool == EditorTool.AddText;
    public bool IsHighlightTool => ActiveTool == EditorTool.Highlight;
    public bool HasSelectedTextAnnotation => SelectedAnnotation is TextAnnotationItem;
    public bool IsTextInspectorVisible => HasDocument && (ActiveTool == EditorTool.AddText || SelectedAnnotation is TextAnnotationItem);
    public bool IsHighlightInspectorVisible => HasDocument && (ActiveTool == EditorTool.Highlight || SelectedAnnotation is HighlightAnnotationItem);

    public bool IsAlignLeft => ActiveTextAlignment == TextAlignment.Left;
    public bool IsAlignCenter => ActiveTextAlignment == TextAlignment.Center;
    public bool IsAlignRight => ActiveTextAlignment == TextAlignment.Right;
    public string TextOpacityPercentageText => $"{Math.Round(ActiveTextOpacity * 100)}%";

    public bool CanUndo => HasDocument && !IsBusy && _undoRedoService.CanUndo;
    public bool CanRedo => HasDocument && !IsBusy && _undoRedoService.CanRedo;

    public string UndoTooltip => _undoRedoService.NextUndoDescription is { } desc
        ? $"Undo {desc} (Ctrl+Z)"
        : "Undo (Ctrl+Z)";

    public string RedoTooltip => _undoRedoService.NextRedoDescription is { } desc
        ? $"Redo {desc} (Ctrl+Y)"
        : "Redo (Ctrl+Y)";

    public int CurrentPageNumber => HasDocument ? CurrentPageIndex + 1 : 0;

    public string PageIndicatorText => HasDocument
        ? $"Page {CurrentPageNumber} / {PageCount}"
        : "No document";

    public string ZoomPercentageText => $"{Math.Round(ZoomFactor * 100)}%";

    public string TabTitle => (HasUnsavedChanges ? "* " : "") + (_document?.DisplayName ?? "Home");

    public string WindowTitle
    {
        get
        {
            if (!HasDocument || _document is null)
            {
                return "PDFDock";
            }

            string dirtyPrefix = HasUnsavedChanges ? "*" : string.Empty;
            return $"{dirtyPrefix}{_document.DisplayName} - PDFDock";
        }
    }

    partial void OnSelectedThumbnailChanged(PageThumbnailItem? value)
    {
        if (_suppressThumbnailSelectionNavigation || value is null || !HasDocument)
        {
            return;
        }

        if (value.PageIndex != CurrentPageIndex)
        {
            _ = NavigateToPageAsync(value.PageIndex);
        }
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        ThemeChanged?.Invoke(value);
    }

    partial void OnActiveFontSizeChanged(double value)
    {
        if (_suppressInspectorSync || SelectedAnnotation is not TextAnnotationItem textItem)
        {
            return;
        }

        double clamped = Math.Clamp(value, 8, 96);
        if (Math.Abs(textItem.FontSizePoints - clamped) < 0.01)
        {
            return;
        }

        double oldSize = textItem.FontSizePoints;
        _ = ExecuteTextPropertyChangeAsync(
            "Change Font Size",
            textItem,
            () => textItem.FontSizePoints = clamped,
            () => textItem.FontSizePoints = oldSize);
    }

    partial void OnActiveFontFamilyChanged(string value)
    {
        if (_suppressInspectorSync || string.IsNullOrWhiteSpace(value) || SelectedAnnotation is not TextAnnotationItem textItem)
        {
            return;
        }

        if (string.Equals(textItem.FontFamilyName, value, StringComparison.Ordinal))
        {
            return;
        }

        string oldFamily = textItem.FontFamilyName;
        _ = ExecuteTextPropertyChangeAsync(
            "Change Font",
            textItem,
            () => textItem.FontFamilyName = value,
            () => textItem.FontFamilyName = oldFamily);
    }

    partial void OnSelectedAnnotationChanged(PdfAnnotationItem? oldValue, PdfAnnotationItem? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
            if (oldValue is TextAnnotationItem oldText)
            {
                oldText.IsEditing = false;
            }
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
            if (newValue is TextAnnotationItem newText)
            {
                SyncInspectorFromTextItem(newText);
            }
            else if (newValue is HighlightAnnotationItem newHighlight)
            {
                ActiveHighlightColor = newHighlight.Color;
            }
        }
    }

    public void UpdateViewportMetrics(double viewportWidth, double displayDpiScale)
    {
        bool widthChanged = Math.Abs(_viewportWidth - viewportWidth) > 1.0;
        _viewportWidth = Math.Max(120, viewportWidth);
        _displayDpiScale = Math.Clamp(displayDpiScale, 1.0, 3.0);

        if (HasDocument && IsFitToWidth && widthChanged)
        {
            ApplyFitToWidthZoom();
            UpdateDisplayedPageDimensions();
            ScheduleCurrentPageRender(debounceMs: 90);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task OpenFileAsync()
    {
        IReadOnlyList<string> selectedPaths = _dialogService.ShowOpenMultiplePdfsDialog("Open PDF documents");
        foreach (string path in selectedPaths)
            await OpenFileFromPathAsync(path);
    }

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task CombinePdfsAsync()
    {
        IReadOnlyList<string> selectedPaths = _dialogService.ShowOpenMultiplePdfsDialog("Select PDFs to Combine");
        if (selectedPaths.Count == 0)
        {
            return;
        }

        if (selectedPaths.Count == 1)
        {
            await OpenFileFromPathAsync(selectedPaths[0]);
            return;
        }

        if (!await ConfirmCanDiscardOrSaveAsync())
        {
            return;
        }

        CancelPendingRenders();
        IsBusy = true;
        StatusMessage = $"Combining {selectedPaths.Count} PDF files...";

        string? oldWorkingPath = _document?.WorkingFilePath;
        string? newWorkingPath = null;

        try
        {
            newWorkingPath = await _editService.CreateWorkingCopyAsync(selectedPaths[0]);
            for (int i = 1; i < selectedPaths.Count; i++)
            {
                await _editService.MergePdfAsync(newWorkingPath, selectedPaths[i]);
            }

            IReadOnlyList<System.Drawing.SizeF> sizes = await _renderService.GetPageSizesAsync(newWorkingPath);
            _renderService.ClearCache();
            _editService.ReleaseWorkingCopy(oldWorkingPath);

            _document = new PdfDocumentState
            {
                OriginalFilePath = null,
                WorkingFilePath = newWorkingPath,
                PageCount = sizes.Count,
                PageSizes = sizes,
                HasUnsavedChanges = true
            };

            HasDocument = true;
            HasUnsavedChanges = true;
            PageCount = sizes.Count;
            CurrentPageIndex = 0;
            JumpToPageText = "1";
            IsFitToWidth = true;

            ResetAnnotationsAndHistory(markDirtyWithoutUndo: true);
            RebuildThumbnailPlaceholders(sizes.Count);
            ApplyFitToWidthZoom();
            UpdateDisplayedPageDimensions();
            SyncThumbnailSelection(0);

            StatusMessage = $"Combined {selectedPaths.Count} PDFs ({PageCount} pages). Use Save to choose output file.";
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(TabTitle));

            await RenderCurrentPageAsync();
            PreloadAdjacentThumbnails(0);
        }
        catch (Exception ex)
        {
            if (newWorkingPath is not null)
            {
                _editService.ReleaseWorkingCopy(newWorkingPath);
            }

            StatusMessage = "Combine failed.";
            _dialogService.ShowError($"Could not combine PDFs:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanOpenFile() => !IsBusy;

    public async Task OpenFileFromPathAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || IsBusy)
        {
            return;
        }

        if (!File.Exists(filePath))
        {
            _dialogService.ShowError($"File not found:\n{filePath}");
            return;
        }

        if (!string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            _dialogService.ShowError("Please select a valid PDF (.pdf) file.");
            return;
        }

        if (HasDocument && OpenInNewTabRequested is { } openTab)
        {
            await openTab(filePath);
            return;
        }

        if (!await ConfirmCanDiscardOrSaveAsync())
        {
            return;
        }

        CancelPendingRenders();
        IsBusy = true;
        StatusMessage = $"Opening {Path.GetFileName(filePath)}...";

        string? oldWorkingPath = _document?.WorkingFilePath;
        string? newWorkingPath = null;

        try
        {
            newWorkingPath = await _editService.CreateWorkingCopyAsync(filePath);
            IReadOnlyList<System.Drawing.SizeF> sizes = await _renderService.GetPageSizesAsync(newWorkingPath);

            _renderService.ClearCache();
            _editService.ReleaseWorkingCopy(oldWorkingPath);

            _document = new PdfDocumentState
            {
                OriginalFilePath = filePath,
                WorkingFilePath = newWorkingPath,
                PageCount = sizes.Count,
                PageSizes = sizes,
                HasUnsavedChanges = false
            };

            HasDocument = true;
            HasUnsavedChanges = false;
            PageCount = sizes.Count;
            CurrentPageIndex = 0;
            JumpToPageText = "1";
            IsFitToWidth = true;

            ResetAnnotationsAndHistory(markDirtyWithoutUndo: false);
            RebuildThumbnailPlaceholders(sizes.Count);
            ApplyFitToWidthZoom();
            UpdateDisplayedPageDimensions();
            SyncThumbnailSelection(0);

            StatusMessage = $"Opened {_document.DisplayName} ({PageCount} {(PageCount == 1 ? "page" : "pages")})";
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(TabTitle));
            RecordRecentFile(filePath);

            await RenderCurrentPageAsync();
            PreloadAdjacentThumbnails(0);
        }
        catch (Exception ex)
        {
            if (newWorkingPath is not null)
            {
                _editService.ReleaseWorkingCopy(newWorkingPath);
            }

            StatusMessage = "Failed to open PDF.";
            _dialogService.ShowError($"Could not open PDF:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditOrSave))]
    private async Task<bool> SaveAsync()
    {
        if (_document is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_document.OriginalFilePath))
        {
            return await SaveAsAsync();
        }

        return await SaveToPathAsync(_document.OriginalFilePath);
    }

    [RelayCommand(CanExecute = nameof(CanEditOrSave))]
    private async Task<bool> SaveAsAsync()
    {
        if (_document is null)
        {
            return false;
        }

        string? destinationPath = _dialogService.ShowSavePdfDialog(_document.DisplayName, "Save PDF As");
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return false;
        }

        return await SaveToPathAsync(destinationPath);
    }

    private async Task<bool> SaveToPathAsync(string destinationPath)
    {
        if (_document is null)
        {
            return false;
        }

        IsBusy = true;
        StatusMessage = $"Saving {Path.GetFileName(destinationPath)}...";

        try
        {
            List<PdfAnnotationItem> annotationsSnapshot = _allAnnotations.ToList();
            List<int> affectedPages = annotationsSnapshot.Select(a => a.PageIndex).Distinct().ToList();

            await _editService.SaveAtomicAsync(_document.WorkingFilePath, destinationPath, annotationsSnapshot);
            _document.OriginalFilePath = destinationPath;
            _document.HasUnsavedChanges = false;

            if (annotationsSnapshot.Count > 0)
            {
                _allAnnotations.Clear();
                ActivePageAnnotations.Clear();
                SelectedAnnotation = null;
                _undoRedoService.Clear();
                _renderService.ClearCache();

                foreach (int pageIdx in affectedPages)
                {
                    if (pageIdx >= 0 && pageIdx < Thumbnails.Count)
                    {
                        Thumbnails[pageIdx].Thumbnail = null;
                    }
                }

                await RenderCurrentPageAsync();
                if (CurrentPageIndex >= 0 && CurrentPageIndex < Thumbnails.Count)
                {
                    await EnsureThumbnailLoadedAsync(Thumbnails[CurrentPageIndex]);
                }
            }

            _cleanUndoCount = _undoRedoService.UndoCount;
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(TabTitle));
            RecordRecentFile(destinationPath);
            StatusMessage = annotationsSnapshot.Count > 0
                ? $"Flattened {annotationsSnapshot.Count} annotation(s) and saved to {destinationPath}"
                : $"Saved to {destinationPath}";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "Save failed.";
            _dialogService.ShowError($"Failed to save PDF:\n{ex.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanEditOrSave() => HasDocument && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanGoPrevious))]
    private async Task PreviousPageAsync()
    {
        if (CurrentPageIndex > 0)
        {
            await NavigateToPageAsync(CurrentPageIndex - 1);
        }
    }

    private bool CanGoPrevious() => HasDocument && CurrentPageIndex > 0;

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextPageAsync()
    {
        if (CurrentPageIndex < PageCount - 1)
        {
            await NavigateToPageAsync(CurrentPageIndex + 1);
        }
    }

    private bool CanGoNext() => HasDocument && CurrentPageIndex < PageCount - 1;

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private async Task JumpToPageAsync()
    {
        if (!HasDocument)
        {
            return;
        }

        if (int.TryParse(JumpToPageText?.Trim(), out int requestedPage))
        {
            int clampedIndex = Math.Clamp(requestedPage - 1, 0, PageCount - 1);
            await NavigateToPageAsync(clampedIndex);
        }
        else
        {
            JumpToPageText = CurrentPageNumber.ToString();
        }
    }

    public async Task NavigateToPageAsync(int pageIndex)
    {
        if (!HasDocument || _document is null)
        {
            return;
        }

        int targetIndex = Math.Clamp(pageIndex, 0, PageCount - 1);
        SelectedAnnotation = null;
        CurrentPageIndex = targetIndex;
        JumpToPageText = (targetIndex + 1).ToString();

        RefreshActivePageAnnotations();

        if (IsFitToWidth)
        {
            ApplyFitToWidthZoom();
        }

        UpdateDisplayedPageDimensions();
        SyncThumbnailSelection(targetIndex);
        ScrollThumbnailIntoViewRequested?.Invoke(targetIndex);

        await RenderCurrentPageAsync();
        PreloadAdjacentThumbnails(targetIndex);
    }

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void ZoomIn() => SetZoom(ZoomFactor + ZoomStep);

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void ZoomOut() => SetZoom(ZoomFactor - ZoomStep);

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void ResetZoom() => SetZoom(1.0);

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void FitToWidth()
    {
        if (!HasDocument)
        {
            return;
        }

        IsFitToWidth = true;
        ApplyFitToWidthZoom();
        UpdateDisplayedPageDimensions();
        ScheduleCurrentPageRender(debounceMs: 40);
    }

    public void AdjustZoomByWheel(int wheelDelta)
    {
        if (!HasDocument || wheelDelta == 0)
        {
            return;
        }

        double factor = wheelDelta > 0 ? 1.12 : 1.0 / 1.12;
        SetZoom(ZoomFactor * factor);
    }

    private void SetZoom(double targetZoom)
    {
        if (!HasDocument)
        {
            return;
        }

        IsFitToWidth = false;
        double clamped = Math.Clamp(Math.Round(targetZoom, 3), MinZoom, MaxZoom);
        if (Math.Abs(clamped - ZoomFactor) < 0.001)
        {
            return;
        }

        ZoomFactor = clamped;
        UpdateDisplayedPageDimensions();
        ScheduleCurrentPageRender(debounceMs: 90);
    }

    [RelayCommand(CanExecute = nameof(CanEditOrSave))]
    private async Task RotateLeftAsync() => await RotateCurrentPageAsync(-90);

    [RelayCommand(CanExecute = nameof(CanEditOrSave))]
    private async Task RotateRightAsync() => await RotateCurrentPageAsync(90);

    private async Task RotateCurrentPageAsync(int deltaDegrees)
    {
        if (_document is null || IsBusy)
        {
            return;
        }

        int pageIndex = CurrentPageIndex;
        string label = deltaDegrees > 0 ? "Rotate 90° Right" : "Rotate 90° Left";

        var action = new DelegateUndoableAction(
            label,
            () => ApplyPageRotationCoreAsync(pageIndex, deltaDegrees),
            () => ApplyPageRotationCoreAsync(pageIndex, -deltaDegrees));

        await _undoRedoService.ExecuteAsync(action);
    }

    private async Task ApplyPageRotationCoreAsync(int pageIndex, int deltaDegrees)
    {
        if (_document is null)
        {
            return;
        }

        CancelPendingRenders();
        IsBusy = true;
        StatusMessage = $"Rotating page {pageIndex + 1}...";

        try
        {
            await _editService.RotatePageAsync(_document.WorkingFilePath, pageIndex, deltaDegrees);
            _renderService.ClearCache();

            IReadOnlyList<System.Drawing.SizeF> sizes = await _renderService.GetPageSizesAsync(_document.WorkingFilePath);
            _document.PageSizes = sizes;
            _document.HasUnsavedChanges = true;
            HasUnsavedChanges = true;

            TransformPageAnnotationsOnRotate(pageIndex, deltaDegrees);

            if (pageIndex >= 0 && pageIndex < Thumbnails.Count)
            {
                Thumbnails[pageIndex].Thumbnail = null;
            }

            if (CurrentPageIndex != pageIndex)
            {
                CurrentPageIndex = pageIndex;
                JumpToPageText = (pageIndex + 1).ToString();
                SyncThumbnailSelection(pageIndex);
                ScrollThumbnailIntoViewRequested?.Invoke(pageIndex);
            }

            RefreshActivePageAnnotations();

            if (IsFitToWidth)
            {
                ApplyFitToWidthZoom();
            }

            UpdateDisplayedPageDimensions();
            StatusMessage = $"Rotated page {pageIndex + 1} ({(deltaDegrees > 0 ? "90° Right" : "90° Left")}).";

            await RenderCurrentPageAsync();
            if (pageIndex >= 0 && pageIndex < Thumbnails.Count)
            {
                await EnsureThumbnailLoadedAsync(Thumbnails[pageIndex]);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = "Rotate failed.";
            _dialogService.ShowError($"Could not rotate page:\n{ex.Message}");
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void TransformPageAnnotationsOnRotate(int pageIndex, int deltaDegrees)
    {
        int normalizedSteps = (((deltaDegrees % 360) + 360) % 360) / 90;
        if (normalizedSteps == 0)
        {
            return;
        }

        foreach (PdfAnnotationItem item in _allAnnotations.Where(a => a.PageIndex == pageIndex))
        {
            for (int s = 0; s < normalizedSteps; s++)
            {
                if (item is HighlightAnnotationItem h)
                {
                    double oldX = h.NormalizedX;
                    double oldY = h.NormalizedY;
                    double oldW = h.NormalizedWidth;
                    double oldH = h.NormalizedHeight;

                    h.NormalizedX = Math.Clamp(1.0 - (oldY + oldH), 0.0, 1.0);
                    h.NormalizedY = Math.Clamp(oldX, 0.0, 1.0);
                    h.NormalizedWidth = oldH;
                    h.NormalizedHeight = oldW;
                }
                else
                {
                    double oldX = item.NormalizedX;
                    double oldY = item.NormalizedY;
                    item.NormalizedX = Math.Clamp(1.0 - oldY, 0.0, 0.98);
                    item.NormalizedY = Math.Clamp(oldX, 0.0, 0.98);
                }
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteCurrentPage))]
    private async Task DeleteCurrentPageAsync()
    {
        if (_document is null || IsBusy)
        {
            return;
        }

        if (PageCount <= 1)
        {
            _dialogService.ShowInfo("Cannot delete the last remaining page of the document.", "Delete Page");
            return;
        }

        int pageToDelete = CurrentPageIndex;
        bool confirmed = _dialogService.Confirm(
            $"Are you sure you want to delete Page {pageToDelete + 1} of {PageCount}?",
            "Delete Page");

        if (!confirmed)
        {
            return;
        }

        CancelPendingRenders();
        IsBusy = true;
        StatusMessage = $"Deleting page {pageToDelete + 1}...";

        try
        {
            await _editService.DeletePageAsync(_document.WorkingFilePath, pageToDelete);
            _renderService.ClearCache();

            IReadOnlyList<System.Drawing.SizeF> sizes = await _renderService.GetPageSizesAsync(_document.WorkingFilePath);
            _document.PageSizes = sizes;
            _document.PageCount = sizes.Count;
            _document.HasUnsavedChanges = true;

            HasUnsavedChanges = true;
            PageCount = sizes.Count;

            _allAnnotations.RemoveAll(a => a.PageIndex == pageToDelete);
            foreach (PdfAnnotationItem item in _allAnnotations.Where(a => a.PageIndex > pageToDelete))
            {
                item.PageIndex--;
            }

            SelectedAnnotation = null;
            _undoRedoService.Clear();
            _cleanUndoCount = -1;

            int nextIndex = Math.Clamp(pageToDelete, 0, PageCount - 1);
            CurrentPageIndex = nextIndex;
            JumpToPageText = (nextIndex + 1).ToString();

            RefreshActivePageAnnotations();
            RebuildThumbnailPlaceholders(PageCount);

            if (IsFitToWidth)
            {
                ApplyFitToWidthZoom();
            }

            UpdateDisplayedPageDimensions();
            SyncThumbnailSelection(nextIndex);
            ScrollThumbnailIntoViewRequested?.Invoke(nextIndex);

            StatusMessage = $"Deleted page {pageToDelete + 1}. Document now has {PageCount} {(PageCount == 1 ? "page" : "pages")}.";

            await RenderCurrentPageAsync();
            PreloadAdjacentThumbnails(nextIndex);
        }
        catch (Exception ex)
        {
            StatusMessage = "Delete failed.";
            _dialogService.ShowError($"Could not delete page:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanDeleteCurrentPage() => HasDocument && !IsBusy && PageCount > 1;

    [RelayCommand(CanExecute = nameof(CanEditOrSave))]
    private async Task MergePdfAsync()
    {
        if (_document is null || IsBusy)
        {
            return;
        }

        string? fileToAppend = _dialogService.ShowOpenPdfDialog("Select PDF to Append");
        if (string.IsNullOrWhiteSpace(fileToAppend))
        {
            return;
        }

        CancelPendingRenders();
        IsBusy = true;
        StatusMessage = $"Appending {Path.GetFileName(fileToAppend)}...";

        try
        {
            int appendedCount = await _editService.MergePdfAsync(_document.WorkingFilePath, fileToAppend);
            _renderService.ClearCache();

            IReadOnlyList<System.Drawing.SizeF> sizes = await _renderService.GetPageSizesAsync(_document.WorkingFilePath);
            int previousCount = PageCount;

            _document.PageSizes = sizes;
            _document.PageCount = sizes.Count;
            _document.HasUnsavedChanges = true;

            _cleanUndoCount = -1;
            HasUnsavedChanges = true;
            PageCount = sizes.Count;

            for (int i = previousCount; i < sizes.Count; i++)
            {
                Thumbnails.Add(new PageThumbnailItem(i));
            }

            StatusMessage = $"Appended {appendedCount} {(appendedCount == 1 ? "page" : "pages")} from {Path.GetFileName(fileToAppend)}.";

            await RenderCurrentPageAsync();
            PreloadAdjacentThumbnails(CurrentPageIndex);
        }
        catch (Exception ex)
        {
            StatusMessage = "Merge failed.";
            _dialogService.ShowError($"Could not append PDF:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
    }

    [RelayCommand(CanExecute = nameof(HasDocument))]
    private void SetTool(EditorTool tool)
    {
        ActiveTool = tool;
        if (tool != EditorTool.Select)
        {
            SelectedAnnotation = null;
        }

        StatusMessage = tool switch
        {
            EditorTool.AddText => "Click anywhere on the page to place a styled text box.",
            EditorTool.Highlight => "Click and drag on the page to draw a highlight.",
            _ => "Click to select, double-click text to edit, drag right edge to wrap."
        };
    }

    [RelayCommand]
    private void StepFontSize(object? deltaParam)
    {
        if (!int.TryParse(deltaParam?.ToString(), out int delta))
        {
            return;
        }

        ActiveFontSize = Math.Clamp(ActiveFontSize + delta, 8, 72);
    }

    [RelayCommand]
    private async Task ToggleBoldAsync()
    {
        bool next = !ActiveIsBold;
        ActiveIsBold = next;
        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.IsBold != next)
        {
            bool prev = textItem.IsBold;
            await ExecuteTextPropertyChangeAsync(
                "Toggle Bold",
                textItem,
                () => textItem.IsBold = next,
                () => textItem.IsBold = prev);
        }
    }

    [RelayCommand]
    private async Task ToggleItalicAsync()
    {
        bool next = !ActiveIsItalic;
        ActiveIsItalic = next;
        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.IsItalic != next)
        {
            bool prev = textItem.IsItalic;
            await ExecuteTextPropertyChangeAsync(
                "Toggle Italic",
                textItem,
                () => textItem.IsItalic = next,
                () => textItem.IsItalic = prev);
        }
    }

    [RelayCommand]
    private async Task ToggleUnderlineAsync()
    {
        bool next = !ActiveIsUnderline;
        ActiveIsUnderline = next;
        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.IsUnderline != next)
        {
            bool prev = textItem.IsUnderline;
            await ExecuteTextPropertyChangeAsync(
                "Toggle Underline",
                textItem,
                () => textItem.IsUnderline = next,
                () => textItem.IsUnderline = prev);
        }
    }

    [RelayCommand]
    private async Task SetTextAlignmentAsync(string alignmentName)
    {
        if (!Enum.TryParse(alignmentName, ignoreCase: true, out TextAlignment next))
        {
            return;
        }

        ActiveTextAlignment = next;
        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.TextAlignment != next)
        {
            TextAlignment prev = textItem.TextAlignment;
            await ExecuteTextPropertyChangeAsync(
                "Change Alignment",
                textItem,
                () => textItem.TextAlignment = next,
                () => textItem.TextAlignment = prev);
        }
    }

    [RelayCommand]
    private async Task SetTextBackgroundColorAsync(string hexColor)
    {
        Color bg = string.Equals(hexColor, "Transparent", StringComparison.OrdinalIgnoreCase)
            ? Colors.Transparent
            : ParseColor(hexColor, Colors.Transparent);
        ActiveTextBackgroundColor = bg;

        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.BackgroundColor != bg)
        {
            Color prev = textItem.BackgroundColor;
            await ExecuteTextPropertyChangeAsync(
                "Change Text Fill",
                textItem,
                () => textItem.BackgroundColor = bg,
                () => textItem.BackgroundColor = prev);
        }
    }

    [RelayCommand]
    private async Task CycleTextOpacityAsync()
    {
        double next = ActiveTextOpacity switch
        {
            > 0.92 => 0.85,
            > 0.72 => 0.65,
            > 0.50 => 0.40,
            _ => 1.0
        };
        ActiveTextOpacity = next;

        if (SelectedAnnotation is TextAnnotationItem textItem && Math.Abs(textItem.Opacity - next) > 0.01)
        {
            double prev = textItem.Opacity;
            await ExecuteTextPropertyChangeAsync(
                "Change Text Opacity",
                textItem,
                () => textItem.Opacity = next,
                () => textItem.Opacity = prev);
        }
    }

    [RelayCommand(CanExecute = nameof(CanDuplicateSelectedText))]
    private async Task DuplicateSelectedTextAsync()
    {
        if (SelectedAnnotation is not TextAnnotationItem source || IsBusy)
        {
            return;
        }

        TextAnnotationItem copy = source.CloneForDuplicate();
        var action = new DelegateUndoableAction(
            "Duplicate Text",
            async () =>
            {
                if (!_allAnnotations.Contains(copy))
                {
                    _allAnnotations.Add(copy);
                }
                await EnsureOnAnnotationPageAsync(copy.PageIndex);
                RefreshActivePageAnnotations();
                SelectedAnnotation = copy;
            },
            async () =>
            {
                _allAnnotations.Remove(copy);
                if (ReferenceEquals(SelectedAnnotation, copy))
                {
                    SelectedAnnotation = null;
                }
                await EnsureOnAnnotationPageAsync(copy.PageIndex);
                RefreshActivePageAnnotations();
            });

        await _undoRedoService.ExecuteAsync(action);
        StatusMessage = "Duplicated text box (Ctrl+Z to undo).";
    }

    private bool CanDuplicateSelectedText() => HasDocument && !IsBusy && SelectedAnnotation is TextAnnotationItem;

    [RelayCommand]
    private async Task SetTextColorAsync(string hexColor)
    {
        Color color = ParseColor(hexColor, Color.FromRgb(17, 24, 39));
        ActiveTextColor = color;

        if (SelectedAnnotation is TextAnnotationItem textItem && textItem.Color != color)
        {
            Color oldColor = textItem.Color;
            await ExecuteTextPropertyChangeAsync(
                "Change Text Color",
                textItem,
                () => textItem.Color = color,
                () => textItem.Color = oldColor);
        }
    }

    [RelayCommand]
    private async Task SetHighlightColorAsync(string hexColor)
    {
        Color color = ParseColor(hexColor, Color.FromRgb(250, 204, 21));
        ActiveHighlightColor = color;

        if (SelectedAnnotation is HighlightAnnotationItem highlightItem && highlightItem.Color != color)
        {
            Color oldColor = highlightItem.Color;
            var action = new DelegateUndoableAction(
                "Change Highlight Color",
                () => { highlightItem.Color = color; return Task.CompletedTask; },
                () => { highlightItem.Color = oldColor; return Task.CompletedTask; });
            await _undoRedoService.ExecuteAsync(action);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        if (!CanUndo)
        {
            return;
        }

        try
        {
            await _undoRedoService.UndoAsync();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"Undo failed:\n{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private async Task RedoAsync()
    {
        if (!CanRedo)
        {
            return;
        }

        try
        {
            await _undoRedoService.RedoAsync();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"Redo failed:\n{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedAnnotation))]
    private async Task DeleteSelectedAnnotationAsync()
    {
        if (SelectedAnnotation is null || IsBusy)
        {
            return;
        }

        PdfAnnotationItem target = SelectedAnnotation;
        var action = new DelegateUndoableAction(
            target is TextAnnotationItem ? "Delete Text" : "Delete Highlight",
            async () =>
            {
                _allAnnotations.Remove(target);
                if (ReferenceEquals(SelectedAnnotation, target))
                {
                    SelectedAnnotation = null;
                }
                await EnsureOnAnnotationPageAsync(target.PageIndex);
                RefreshActivePageAnnotations();
            },
            async () =>
            {
                if (!_allAnnotations.Contains(target))
                {
                    _allAnnotations.Add(target);
                }
                await EnsureOnAnnotationPageAsync(target.PageIndex);
                RefreshActivePageAnnotations();
                SelectedAnnotation = target;
            });

        await _undoRedoService.ExecuteAsync(action);
        StatusMessage = "Deleted annotation (Ctrl+Z to undo).";
    }

    private bool CanDeleteSelectedAnnotation() => HasDocument && !IsBusy && SelectedAnnotation is not null;

    public TextAnnotationItem CreateTextAnnotation(double normalizedX, double normalizedY)
    {
        var item = new TextAnnotationItem(
            CurrentPageIndex,
            Math.Clamp(normalizedX, 0.0, 0.94),
            Math.Clamp(normalizedY, 0.0, 0.94),
            string.Empty,
            ActiveFontSize,
            ActiveTextColor,
            ActiveFontFamily,
            ActiveIsBold,
            ActiveIsItalic,
            ActiveIsUnderline,
            ActiveTextAlignment,
            ActiveTextBackgroundColor,
            ActiveTextOpacity)
        {
            IsEditing = true
        };

        _uncommittedDraftIds.Add(item.Id);
        _allAnnotations.Add(item);
        RefreshActivePageAnnotations();
        SelectedAnnotation = item;
        ActiveTool = EditorTool.Select;
        StatusMessage = "Type text, then click outside or press Esc / Ctrl+Enter to finish.";
        return item;
    }

    public async Task<HighlightAnnotationItem> CreateHighlightAnnotationAsync(
        double normalizedX,
        double normalizedY,
        double normalizedWidth,
        double normalizedHeight)
    {
        var item = new HighlightAnnotationItem(
            CurrentPageIndex,
            Math.Clamp(normalizedX, 0.0, 1.0),
            Math.Clamp(normalizedY, 0.0, 1.0),
            Math.Clamp(normalizedWidth, 0.005, 1.0),
            Math.Clamp(normalizedHeight, 0.005, 1.0),
            ActiveHighlightColor);

        var action = new DelegateUndoableAction(
            "Add Highlight",
            async () =>
            {
                if (!_allAnnotations.Contains(item))
                {
                    _allAnnotations.Add(item);
                }
                await EnsureOnAnnotationPageAsync(item.PageIndex);
                RefreshActivePageAnnotations();
                SelectedAnnotation = item;
            },
            async () =>
            {
                _allAnnotations.Remove(item);
                if (ReferenceEquals(SelectedAnnotation, item))
                {
                    SelectedAnnotation = null;
                }
                await EnsureOnAnnotationPageAsync(item.PageIndex);
                RefreshActivePageAnnotations();
            });

        await _undoRedoService.ExecuteAsync(action);
        StatusMessage = "Added highlight (Ctrl+Z to undo).";
        return item;
    }

    public void CommitAnnotationMove(PdfAnnotationItem item, double oldX, double oldY, double newX, double newY)
    {
        if (Math.Abs(newX - oldX) < 0.0005 && Math.Abs(newY - oldY) < 0.0005)
        {
            return;
        }

        string label = item is TextAnnotationItem ? "Move Text" : "Move Highlight";
        var action = new DelegateUndoableAction(
            label,
            async () =>
            {
                item.NormalizedX = newX;
                item.NormalizedY = newY;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            },
            async () =>
            {
                item.NormalizedX = oldX;
                item.NormalizedY = oldY;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            });

        _undoRedoService.PushExecuted(action);
    }

    public void CommitTextEdit(TextAnnotationItem item, string oldText, string newText)
    {
        if (_uncommittedDraftIds.Remove(item.Id))
        {
            if (string.IsNullOrWhiteSpace(newText))
            {
                _allAnnotations.Remove(item);
                if (ReferenceEquals(SelectedAnnotation, item))
                {
                    SelectedAnnotation = null;
                }
                RefreshActivePageAnnotations();
                StatusMessage = "Cancelled empty text box.";
                return;
            }

            string finalText = newText;
            var addAction = new DelegateUndoableAction(
                "Add Text",
                async () =>
                {
                    item.Text = finalText;
                    if (!_allAnnotations.Contains(item))
                    {
                        _allAnnotations.Add(item);
                    }
                    await EnsureOnAnnotationPageAsync(item.PageIndex);
                    RefreshActivePageAnnotations();
                    SelectedAnnotation = item;
                },
                async () =>
                {
                    _allAnnotations.Remove(item);
                    if (ReferenceEquals(SelectedAnnotation, item))
                    {
                        SelectedAnnotation = null;
                    }
                    await EnsureOnAnnotationPageAsync(item.PageIndex);
                    RefreshActivePageAnnotations();
                });

            _undoRedoService.PushExecuted(addAction);
            StatusMessage = "Added text box (drag right edge to wrap, Ctrl+Z to undo).";
            return;
        }

        if (string.Equals(oldText, newText, StringComparison.Ordinal))
        {
            return;
        }

        var action = new DelegateUndoableAction(
            "Edit Text",
            async () =>
            {
                item.Text = newText;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            },
            async () =>
            {
                item.Text = oldText;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            });

        _undoRedoService.PushExecuted(action);
    }

    public void PreviewTextScale(TextAnnotationItem item)
    {
        SyncInspectorFromTextItem(item);
    }

    public void CommitTextTransform(
        TextAnnotationItem item,
        double oldX,
        double oldY,
        double oldFontSize,
        double? oldBoxWidth,
        double newX,
        double newY,
        double newFontSize,
        double? newBoxWidth)
    {
        if (Math.Abs(oldX - newX) < 0.0005 &&
            Math.Abs(oldY - newY) < 0.0005 &&
            Math.Abs(oldFontSize - newFontSize) < 0.1 &&
            oldBoxWidth == newBoxWidth)
        {
            return;
        }

        string label = Math.Abs(oldFontSize - newFontSize) >= 0.1 ? "Scale Text" : "Resize Text Box";
        var action = new DelegateUndoableAction(
            label,
            async () =>
            {
                item.NormalizedX = newX;
                item.NormalizedY = newY;
                item.FontSizePoints = newFontSize;
                item.NormalizedBoxWidth = newBoxWidth;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
                SyncInspectorFromTextItem(item);
            },
            async () =>
            {
                item.NormalizedX = oldX;
                item.NormalizedY = oldY;
                item.FontSizePoints = oldFontSize;
                item.NormalizedBoxWidth = oldBoxWidth;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
                SyncInspectorFromTextItem(item);
            });

        _undoRedoService.PushExecuted(action);
        StatusMessage = $"{label} ({Math.Round(newFontSize)} pt). Ctrl+Z to undo.";
    }

    public void CommitHighlightTransform(
        HighlightAnnotationItem item,
        double oldX,
        double oldY,
        double oldWidth,
        double oldHeight,
        double newX,
        double newY,
        double newWidth,
        double newHeight)
    {
        if (Math.Abs(oldX - newX) < 0.0005 &&
            Math.Abs(oldY - newY) < 0.0005 &&
            Math.Abs(oldWidth - newWidth) < 0.0005 &&
            Math.Abs(oldHeight - newHeight) < 0.0005)
        {
            return;
        }

        var action = new DelegateUndoableAction(
            "Resize Highlight",
            async () =>
            {
                item.NormalizedX = newX;
                item.NormalizedY = newY;
                item.NormalizedWidth = newWidth;
                item.NormalizedHeight = newHeight;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            },
            async () =>
            {
                item.NormalizedX = oldX;
                item.NormalizedY = oldY;
                item.NormalizedWidth = oldWidth;
                item.NormalizedHeight = oldHeight;
                await EnsureOnAnnotationPageAsync(item.PageIndex);
            });

        _undoRedoService.PushExecuted(action);
    }

    public void SelectAnnotation(PdfAnnotationItem? item)
    {
        SelectedAnnotation = item;
    }

    private async Task ExecuteTextPropertyChangeAsync(
        string description,
        TextAnnotationItem target,
        Action applyNew,
        Action applyOld)
    {
        var action = new DelegateUndoableAction(
            description,
            async () =>
            {
                applyNew();
                await EnsureOnAnnotationPageAsync(target.PageIndex);
                SyncInspectorFromTextItem(target);
            },
            async () =>
            {
                applyOld();
                await EnsureOnAnnotationPageAsync(target.PageIndex);
                SyncInspectorFromTextItem(target);
            });

        await _undoRedoService.ExecuteAsync(action);
    }

    private async Task EnsureOnAnnotationPageAsync(int pageIndex)
    {
        if (HasDocument && pageIndex >= 0 && pageIndex < PageCount && CurrentPageIndex != pageIndex)
        {
            await NavigateToPageAsync(pageIndex);
        }
    }

    private void RefreshActivePageAnnotations()
    {
        ActivePageAnnotations.Clear();
        foreach (PdfAnnotationItem item in _allAnnotations.Where(a => a.PageIndex == CurrentPageIndex))
        {
            ActivePageAnnotations.Add(item);
        }
    }

    private void ResetAnnotationsAndHistory(bool markDirtyWithoutUndo)
    {
        _allAnnotations.Clear();
        _uncommittedDraftIds.Clear();
        ActivePageAnnotations.Clear();
        SelectedAnnotation = null;
        ActiveTool = EditorTool.Select;
        _undoRedoService.Clear();
        _cleanUndoCount = markDirtyWithoutUndo ? -1 : 0;
    }

    private void SyncInspectorFromTextItem(TextAnnotationItem textItem)
    {
        if (!ReferenceEquals(SelectedAnnotation, textItem))
        {
            return;
        }

        _suppressInspectorSync = true;
        try
        {
            ActiveFontFamily = textItem.FontFamilyName;
            ActiveFontSize = textItem.FontSizePoints;
            ActiveIsBold = textItem.IsBold;
            ActiveIsItalic = textItem.IsItalic;
            ActiveIsUnderline = textItem.IsUnderline;
            ActiveTextAlignment = textItem.TextAlignment;
            ActiveTextColor = textItem.Color;
            ActiveTextBackgroundColor = textItem.BackgroundColor;
            ActiveTextOpacity = textItem.Opacity;
        }
        finally
        {
            _suppressInspectorSync = false;
        }
    }

    private void OnUndoRedoStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();

        bool dirty = _cleanUndoCount < 0 || _undoRedoService.UndoCount != _cleanUndoCount;
        if (_document is not null)
        {
            _document.HasUnsavedChanges = dirty;
        }

        HasUnsavedChanges = dirty;
    }

    private static Color ParseColor(string hexColor, Color fallback)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hexColor);
        }
        catch
        {
            return fallback;
        }
    }

    public async Task<bool> ConfirmCanDiscardOrSaveAsync()
    {
        if (!HasDocument || !HasUnsavedChanges || _document is null)
        {
            return true;
        }

        UnsavedChangesChoice choice = _dialogService.ConfirmUnsavedChanges(_document.DisplayName);
        return choice switch
        {
            UnsavedChangesChoice.Save => await SaveAsync(),
            UnsavedChangesChoice.Discard => true,
            _ => false
        };
    }

    public async Task EnsureThumbnailLoadedAsync(PageThumbnailItem item)
    {
        if (_document is null || item.Thumbnail is not null || item.IsLoading)
        {
            return;
        }

        string workingPath = _document.WorkingFilePath;
        item.IsLoading = true;

        try
        {
            BitmapSource thumb = await _renderService.RenderThumbnailAsync(workingPath, item.PageIndex, targetWidth: 140);
            if (_document?.WorkingFilePath == workingPath && item.PageIndex < Thumbnails.Count)
            {
                item.Thumbnail = thumb;
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation on document switch/edit.
        }
        catch
        {
            // Leave thumbnail empty rather than crashing the sidebar if one page fails.
        }
        finally
        {
            item.IsLoading = false;
        }
    }

    private void RebuildThumbnailPlaceholders(int count)
    {
        _suppressThumbnailSelectionNavigation = true;
        try
        {
            Thumbnails.Clear();
            for (int i = 0; i < count; i++)
            {
                Thumbnails.Add(new PageThumbnailItem(i));
            }
        }
        finally
        {
            _suppressThumbnailSelectionNavigation = false;
        }
    }

    private void SyncThumbnailSelection(int pageIndex)
    {
        _suppressThumbnailSelectionNavigation = true;
        try
        {
            for (int i = 0; i < Thumbnails.Count; i++)
            {
                Thumbnails[i].IsSelected = i == pageIndex;
            }

            SelectedThumbnail = pageIndex >= 0 && pageIndex < Thumbnails.Count
                ? Thumbnails[pageIndex]
                : null;
        }
        finally
        {
            _suppressThumbnailSelectionNavigation = false;
        }
    }

    private void ApplyFitToWidthZoom()
    {
        if (_document is null || CurrentPageIndex < 0 || CurrentPageIndex >= _document.PageSizes.Count)
        {
            return;
        }

        System.Drawing.SizeF pageSize = _document.PageSizes[CurrentPageIndex];
        double pageDipWidthAt100 = Math.Max(1.0, pageSize.Width * PointsToDip);
        double availableWidth = Math.Max(120.0, _viewportWidth - 48.0);
        ZoomFactor = Math.Clamp(Math.Round(availableWidth / pageDipWidthAt100, 3), MinZoom, MaxZoom);
    }

    private void UpdateDisplayedPageDimensions()
    {
        if (_document is null || CurrentPageIndex < 0 || CurrentPageIndex >= _document.PageSizes.Count)
        {
            DisplayedPageWidth = 0;
            DisplayedPageHeight = 0;
            return;
        }

        System.Drawing.SizeF size = _document.PageSizes[CurrentPageIndex];
        DisplayedPageWidth = Math.Max(1, size.Width * PointsToDip * ZoomFactor);
        DisplayedPageHeight = Math.Max(1, size.Height * PointsToDip * ZoomFactor);
    }

    private void ScheduleCurrentPageRender(int debounceMs)
    {
        _pageRenderCts?.Cancel();
        _pageRenderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _pageRenderCts = cts;

        _ = DebouncedRenderAsync(debounceMs, cts.Token);
    }

    private async Task DebouncedRenderAsync(int debounceMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(debounceMs, ct);
            await RenderCurrentPageInternalAsync(ct);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer zoom or navigation event.
        }
    }

    private async Task RenderCurrentPageAsync()
    {
        _pageRenderCts?.Cancel();
        _pageRenderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _pageRenderCts = cts;

        await RenderCurrentPageInternalAsync(cts.Token);
    }

    private async Task RenderCurrentPageInternalAsync(CancellationToken ct)
    {
        if (_document is null || CurrentPageIndex < 0 || CurrentPageIndex >= PageCount)
        {
            return;
        }

        string workingPath = _document.WorkingFilePath;
        int pageIndex = CurrentPageIndex;
        int renderDpi = CalculateRenderDpi();

        try
        {
            BitmapSource bitmap = await _renderService.RenderPageAsync(workingPath, pageIndex, renderDpi, ct);
            if (!ct.IsCancellationRequested && _document?.WorkingFilePath == workingPath && CurrentPageIndex == pageIndex)
            {
                CurrentPageImage = bitmap;
                PrefetchNeighborPages(workingPath, pageIndex, renderDpi, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during rapid paging or zooming.
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                StatusMessage = $"Render error on page {pageIndex + 1}: {ex.Message}";
            }
        }
    }

    private int CalculateRenderDpi()
    {
        return Math.Clamp((int)Math.Round(96.0 * ZoomFactor * _displayDpiScale), 48, 384);
    }

    private void PrefetchNeighborPages(string workingPath, int centerPageIndex, int dpi, CancellationToken ct)
    {
        _ = Task.Run(async () =>
        {
            int[] neighbors = [centerPageIndex + 1, centerPageIndex - 1];
            foreach (int neighbor in neighbors)
            {
                if (ct.IsCancellationRequested || neighbor < 0 || neighbor >= PageCount)
                {
                    continue;
                }

                try
                {
                    await _renderService.RenderPageAsync(workingPath, neighbor, dpi, ct);
                }
                catch
                {
                    // Non-critical prefetch.
                }
            }
        }, ct);
    }

    private void PreloadAdjacentThumbnails(int centerPageIndex)
    {
        if (_document is null)
        {
            return;
        }

        _thumbnailBatchCts?.Cancel();
        _thumbnailBatchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _thumbnailBatchCts = cts;

        int start = Math.Max(0, centerPageIndex - 4);
        int end = Math.Min(Thumbnails.Count - 1, centerPageIndex + 8);
        var itemsToLoad = Enumerable.Range(start, end - start + 1)
            .Select(i => Thumbnails[i])
            .Where(item => item.Thumbnail is null)
            .ToList();

        _ = Task.Run(async () =>
        {
            foreach (PageThumbnailItem item in itemsToLoad)
            {
                if (cts.IsCancellationRequested)
                {
                    break;
                }

                await EnsureThumbnailLoadedAsync(item);
            }
        }, cts.Token);
    }

    private void CancelPendingRenders()
    {
        _pageRenderCts?.Cancel();
        _pageRenderCts?.Dispose();
        _pageRenderCts = null;

        _thumbnailBatchCts?.Cancel();
        _thumbnailBatchCts?.Dispose();
        _thumbnailBatchCts = null;
    }

    [RelayCommand]
    private async Task OpenRecentFileAsync(RecentFileItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (!File.Exists(item.FilePath))
        {
            RecentFiles.Remove(item);
            SaveRecentFiles();
            OnPropertyChanged(nameof(HasRecentFiles));
            _dialogService.ShowError($"File no longer exists:\n{item.FilePath}");
            return;
        }

        await OpenFileFromPathAsync(item.FilePath);
    }

    [RelayCommand]
    private void ClearRecentFiles()
    {
        RecentFiles.Clear();
        SaveRecentFiles();
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    private void LoadRecentFiles()
    {
        try
        {
            if (!File.Exists(RecentFilesStorePath))
            {
                return;
            }

            string json = File.ReadAllText(RecentFilesStorePath);
            List<RecentFileItem>? items = JsonSerializer.Deserialize<List<RecentFileItem>>(json);
            if (items is null)
            {
                return;
            }

            RecentFiles.Clear();
            foreach (RecentFileItem entry in items.Where(i => File.Exists(i.FilePath)).Take(MaxRecentFiles))
            {
                RecentFiles.Add(entry);
            }

            OnPropertyChanged(nameof(HasRecentFiles));
        }
        catch
        {
            // Ignore malformed recent list.
        }
    }

    public void RefreshRecentFiles() => LoadRecentFiles();

    private void RecordRecentFile(string filePath)
    {
        try
        {
            LoadRecentFiles();
            string fullPath = Path.GetFullPath(filePath);
            RecentFileItem? existing = RecentFiles.FirstOrDefault(
                r => string.Equals(r.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                RecentFiles.Remove(existing);
            }

            RecentFiles.Insert(0, new RecentFileItem
            {
                FilePath = fullPath,
                LastOpenedUtc = DateTime.UtcNow
            });

            while (RecentFiles.Count > MaxRecentFiles)
            {
                RecentFiles.RemoveAt(RecentFiles.Count - 1);
            }

            SaveRecentFiles();
            OnPropertyChanged(nameof(HasRecentFiles));
        }
        catch
        {
            // Non-critical persistence.
        }
    }

    private void SaveRecentFiles()
    {
        try
        {
            string? dir = Path.GetDirectoryName(RecentFilesStorePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(RecentFiles.ToList());
            File.WriteAllText(RecentFilesStorePath, json);
        }
        catch
        {
            // Non-critical persistence.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _undoRedoService.StateChanged -= OnUndoRedoStateChanged;
        CancelPendingRenders();
        CurrentPageImage = null;
        ActivePageAnnotations.Clear();
        _allAnnotations.Clear();
        Thumbnails.Clear();
        _renderService.ClearCache();
        _editService.ReleaseWorkingCopy(_document?.WorkingFilePath);
        _document = null;
    }

    private sealed class DelegateUndoableAction(
        string description,
        Func<Task> executeAsync,
        Func<Task> undoAsync) : IUndoableAction
    {
        public string Description => description;
        public Task ExecuteAsync() => executeAsync();
        public Task UndoAsync() => undoAsync();
    }
}
