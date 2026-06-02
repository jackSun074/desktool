using DeskTool.Models;
using DeskTool.Services;
using System.Windows;
using System.Windows.Controls;

namespace DeskTool.Views;

public partial class SettingsDialog : Window
{
    private readonly ThemeService _themeService = new();

    public SettingsDialog(AppTheme currentTheme, bool closeToTray)
    {
        InitializeComponent();
        ThemeComboBox.SelectedValue = currentTheme.ToString();
        CloseToTrayCheckBox.IsChecked = closeToTray;
    }

    public AppTheme SelectedTheme { get; private set; } = AppTheme.Dark;

    public bool CloseToTray { get; private set; }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (ThemeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && System.Enum.TryParse<AppTheme>(tag, out var theme))
        {
            SelectedTheme = theme;
        }

        CloseToTray = CloseToTrayCheckBox.IsChecked == true;
        _themeService.SaveCloseToTray(CloseToTray);

        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
