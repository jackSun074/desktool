using DeskTool.Services;
using System.Windows;

namespace DeskTool;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var themeService = new ThemeService();
        themeService.ApplyTheme(themeService.LoadTheme());
    }
}

