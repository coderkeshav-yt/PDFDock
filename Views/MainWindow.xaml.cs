using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PDFDock.Services;
using PDFDock.ViewModels;

namespace PDFDock.Views;

public partial class MainWindow : Window
{
    private readonly IDialogService _dialogs = new WpfDialogService();
    private bool _dark;
    private bool _closingConfirmed;
    private bool _closingInProgress;

    public MainWindow(bool dark)
    {
        InitializeComponent();
        _dark = dark;
        AddTab();
        DocumentTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == DocumentTabs && DocumentTabs.SelectedItem is DocumentSession session)
                session.ViewModel.RefreshRecentFiles();
        };
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
    }

    private DocumentSession AddTab()
    {
        var session = new DocumentSession(_dark);
        session.ViewModel.OpenInNewTabRequested += OpenPathInNewTabAsync;
        session.ViewModel.ThemeChanged += OnThemeChanged;
        DocumentTabs.Items.Add(session);
        DocumentTabs.SelectedItem = session;
        return session;
    }

    private void OnThemeChanged(bool dark)
    {
        if (_dark == dark) return;
        _dark = dark;
        foreach (DocumentSession session in DocumentTabs.Items)
            session.ViewModel.IsDarkTheme = dark;
        ((App)Application.Current).ApplyTheme(dark);
        ApplyTitleBarTheme();
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void ApplyTitleBarTheme()
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int value = _dark ? 1 : 0;
        if (handle != IntPtr.Zero)
            _ = DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
    }

    public async Task OpenPathsAsync(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            var current = DocumentTabs.SelectedItem as DocumentSession;
            if (current is not null && !current.ViewModel.HasDocument && !current.ViewModel.IsBusy)
                await current.ViewModel.OpenFileFromPathAsync(path);
            else
                await OpenPathInNewTabAsync(path);
        }
    }

    private async Task OpenPathInNewTabAsync(string path)
    {
        DocumentSession session = AddTab();
        await session.ViewModel.OpenFileFromPathAsync(path);
        if (!session.ViewModel.HasDocument && !session.ViewModel.IsBusy)
            RemoveTab(session);
    }

    private async void NewTab_Click(object sender, RoutedEventArgs e)
    {
        await BrowseForTabsAsync();
    }

    private async Task BrowseForTabsAsync()
    {
        IReadOnlyList<string> paths = _dialogs.ShowOpenMultiplePdfsDialog("Open PDF documents");
        await OpenPathsAsync(paths);
    }

    private async void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DocumentSession session })
            await CloseTabAsync(session);
    }

    private async Task CloseTabAsync(DocumentSession session)
    {
        if (session.ViewModel.IsBusy) return;
        if (!await session.ViewModel.ConfirmCanDiscardOrSaveAsync()) return;
        RemoveTab(session);
        if (DocumentTabs.Items.Count == 0) AddTab();
    }

    private void RemoveTab(DocumentSession session)
    {
        session.ViewModel.OpenInNewTabRequested -= OpenPathInNewTabAsync;
        session.ViewModel.ThemeChanged -= OnThemeChanged;
        DocumentTabs.Items.Remove(session);
        session.Dispose();
    }

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.T)
            {
                e.Handled = true;
                await BrowseForTabsAsync();
                return;
            }
            if (e.Key == Key.W && DocumentTabs.SelectedItem is DocumentSession session)
            {
                e.Handled = true;
                await CloseTabAsync(session);
                return;
            }
            if (e.Key == Key.Tab && DocumentTabs.Items.Count > 1)
            {
                e.Handled = true;
                int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
                DocumentTabs.SelectedIndex = (DocumentTabs.SelectedIndex + step + DocumentTabs.Items.Count) % DocumentTabs.Items.Count;
                return;
            }
            if (e.Key == Key.O && DocumentTabs.SelectedItem is DocumentSession active)
            {
                e.Handled = true;
                if (active.ViewModel.OpenFileCommand.CanExecute(null))
                    await active.ViewModel.OpenFileCommand.ExecuteAsync(null);
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closingConfirmed)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        if (_closingInProgress) return;
        _closingInProgress = true;
        try
        {
            var sessions = DocumentTabs.Items.Cast<DocumentSession>().ToList();
            foreach (DocumentSession session in sessions)
            {
                DocumentTabs.SelectedItem = session;
                if (session.ViewModel.IsBusy || !await session.ViewModel.ConfirmCanDiscardOrSaveAsync())
                    return;
            }
            _closingConfirmed = true;
            foreach (DocumentSession session in sessions) RemoveTab(session);
            Close();
        }
        finally
        {
            _closingInProgress = false;
        }
    }
}

public sealed class DocumentSession : IDisposable
{
    private readonly PdfRenderService _render = new();
    private readonly PdfEditService _edit = new();
    public MainViewModel ViewModel { get; }
    public DocumentView View { get; }

    public DocumentSession(bool dark)
    {
        ViewModel = new MainViewModel(_render, _edit, new WpfDialogService(), new UndoRedoService())
        {
            IsDarkTheme = dark
        };
        View = new DocumentView(ViewModel);
    }

    public void Dispose()
    {
        View.Detach();
        ViewModel.Dispose();
        _render.Dispose();
        _edit.Dispose();
    }
}
