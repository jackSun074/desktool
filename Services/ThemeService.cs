using DeskTool.Models;
using System;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace DeskTool.Services;

public sealed class ThemeService
{
    private readonly string _settingsPath;

    public ThemeService()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskLink");
        Directory.CreateDirectory(directory);
        _settingsPath = Path.Combine(directory, "settings.json");
    }

    public AppTheme LoadTheme()
    {
        if (!File.Exists(_settingsPath))
        {
            return AppTheme.Dark;
        }

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath));
            return Enum.TryParse<AppTheme>(settings?.Theme, out var theme) ? theme : AppTheme.Dark;
        }
        catch
        {
            return AppTheme.Dark;
        }
    }

    public void SaveTheme(AppTheme theme)
    {
        var json = JsonSerializer.Serialize(new AppSettings { Theme = theme.ToString() }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_settingsPath, json);
    }

    public void ApplyTheme(AppTheme theme)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        for (var i = dictionaries.Count - 1; i >= 0; i--)
        {
            var source = dictionaries[i].Source?.OriginalString ?? string.Empty;
            if (source.Contains("Themes/", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries.RemoveAt(i);
            }
        }

        dictionaries.Insert(0, new ResourceDictionary
        {
            Source = new Uri($"Themes/{theme}Theme.xaml", UriKind.Relative)
        });
    }

    private sealed class AppSettings
    {
        public string Theme { get; set; } = AppTheme.Dark.ToString();
    }
}
