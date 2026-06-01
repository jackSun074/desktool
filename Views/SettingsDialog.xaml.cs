using DeskTool.Models;
using System.Windows;
using System.Windows.Controls;

namespace DeskTool.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog(AppTheme currentTheme)
    {
        InitializeComponent();
        ThemeComboBox.SelectedValue = currentTheme.ToString();
    }

    public AppTheme SelectedTheme { get; private set; } = AppTheme.Dark;

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (ThemeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && System.Enum.TryParse<AppTheme>(tag, out var theme))
        {
            SelectedTheme = theme;
        }

        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
