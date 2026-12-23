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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool systemDark = IsWindowsDarkModeEnabled();
        ApplyTheme(systemDark);
        var mainWindow = new MainWindow(systemDark);
        MainWindow = mainWindow;
        mainWindow.Show();
        await mainWindow.OpenPathsAsync(e.Args.Where(File.Exists));
    }

    internal void ApplyTheme(bool useDarkTheme)
    {
        if (Resources.MergedDictionaries.Count == 0) return;
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = useDarkTheme ? DarkThemeUri : LightThemeUri
        };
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

}
