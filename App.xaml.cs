using System.IO;
using System.Windows;
using Microsoft.Win32;
using PDFDock.Services;
using PDFDock.ViewModels;
using PDFDock.Views;

namespace PDFDock;

/// <summary>
/// Application composition root, theme switcher, and deterministic resource cleanup.
/// </summary>
public partial class App : Application
{
    private static readonly Uri LightThemeUri = new("Views/Themes/LightTheme.xaml", UriKind.Relative);
    private static readonly Uri DarkThemeUri = new("Views/Themes/DarkTheme.xaml", UriKind.Relative);

    private IPdfRenderService? _renderService;
    private IPdfEditService? _editService;
    private MainViewModel? _mainViewModel;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool systemDark = IsWindowsDarkModeEnabled();
        ApplyTheme(systemDark);

        _renderService = new PdfRenderService();
        _editService = new PdfEditService();
        IDialogService dialogService = new WpfDialogService();
        IUndoRedoService undoRedoService = new UndoRedoService();

        _mainViewModel = new MainViewModel(_renderService, _editService, dialogService, undoRedoService)
        {
            IsDarkTheme = systemDark
        };
        _mainViewModel.ThemeChanged += ApplyTheme;

        var mainWindow = new MainWindow(_mainViewModel);
        MainWindow = mainWindow;
        mainWindow.Show();

        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
        {
            await _mainViewModel.OpenFileFromPathAsync(e.Args[0]);
        }
    }

    private void ApplyTheme(bool useDarkTheme)
    {
        if (Resources.MergedDictionaries.Count == 0)
        {
            return;
        }

        Uri targetUri = useDarkTheme ? DarkThemeUri : LightThemeUri;
        Resources.MergedDictionaries[0] = new ResourceDictionary { Source = targetUri };
    }

    private static bool IsWindowsDarkModeEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? value = key?.GetValue("AppsUseLightTheme");
            return value is int intValue && intValue == 0;
        }
        catch
        {
            return false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_mainViewModel is not null)
        {
            _mainViewModel.ThemeChanged -= ApplyTheme;
            _mainViewModel.Dispose();
        }

        _renderService?.Dispose();
        _editService?.Dispose();

        base.OnExit(e);
    }
}
