using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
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

    private PdfDocumentState? _document;
    private CancellationTokenSource? _pageRenderCts;
    private CancellationTokenSource? _thumbnailBatchCts;
    private double _viewportWidth = 800;
    private double _displayDpiScale = 1.0;
    private bool _suppressThumbnailSelectionNavigation;
    private bool _disposed;

    public MainViewModel(
        IPdfRenderService renderService,
        IPdfEditService editService,
        IDialogService dialogService)
    {
        _renderService = renderService;
        _editService = editService;
        _dialogService = dialogService;
        LoadRecentFiles();
    }

    public event Action<bool>? ThemeChanged;
    public event Action<int>? ScrollThumbnailIntoViewRequested;

    public ObservableCollection<PageThumbnailItem> Thumbnails { get; } = [];
    public ObservableCollection<RecentFileItem> RecentFiles { get; } = [];

    public bool HasRecentFiles => RecentFiles.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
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
    private bool _hasDocument;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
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

    public int CurrentPageNumber => HasDocument ? CurrentPageIndex + 1 : 0;

    public string PageIndicatorText => HasDocument
        ? $"Page {CurrentPageNumber} / {PageCount}"
        : "No document";

    public string ZoomPercentageText => $"{Math.Round(ZoomFactor * 100)}%";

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
        string? selectedPath = _dialogService.ShowOpenPdfDialog("Open PDF Document");
        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return;
        }

        await OpenFileFromPathAsync(selectedPath);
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

            RebuildThumbnailPlaceholders(sizes.Count);
            ApplyFitToWidthZoom();
            UpdateDisplayedPageDimensions();
            SyncThumbnailSelection(0);

            StatusMessage = $"Combined {selectedPaths.Count} PDFs ({PageCount} pages). Use Save to choose output file.";
            OnPropertyChanged(nameof(WindowTitle));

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

            RebuildThumbnailPlaceholders(sizes.Count);
            ApplyFitToWidthZoom();
            UpdateDisplayedPageDimensions();
            SyncThumbnailSelection(0);

            StatusMessage = $"Opened {_document.DisplayName} ({PageCount} {(PageCount == 1 ? "page" : "pages")})";
            OnPropertyChanged(nameof(WindowTitle));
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
            await _editService.SaveAtomicAsync(_document.WorkingFilePath, destinationPath);
            _document.OriginalFilePath = destinationPath;
            _document.HasUnsavedChanges = false;
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(WindowTitle));
            RecordRecentFile(destinationPath);
            StatusMessage = $"Saved to {destinationPath}";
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
        CurrentPageIndex = targetIndex;
        JumpToPageText = (targetIndex + 1).ToString();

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

            if (pageIndex >= 0 && pageIndex < Thumbnails.Count)
            {
                Thumbnails[pageIndex].Thumbnail = null;
            }

            if (IsFitToWidth)
            {
                ApplyFitToWidthZoom();
            }

            UpdateDisplayedPageDimensions();
            StatusMessage = $"Rotated page {pageIndex + 1} ({(deltaDegrees > 0 ? "90° Right" : "90° Left")}).";

            await RenderCurrentPageAsync();
            await EnsureThumbnailLoadedAsync(Thumbnails[pageIndex]);
        }
        catch (Exception ex)
        {
            StatusMessage = "Rotate failed.";
            _dialogService.ShowError($"Could not rotate page:\n{ex.Message}");
        }
        finally
        {
            IsBusy = false;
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

            int nextIndex = Math.Clamp(pageToDelete, 0, PageCount - 1);
            CurrentPageIndex = nextIndex;
            JumpToPageText = (nextIndex + 1).ToString();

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

    private void RecordRecentFile(string filePath)
    {
        try
        {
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
        CancelPendingRenders();
        CurrentPageImage = null;
        Thumbnails.Clear();
        _renderService.ClearCache();
        _editService.ReleaseWorkingCopy(_document?.WorkingFilePath);
        _document = null;
    }
}
