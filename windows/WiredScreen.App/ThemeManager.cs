using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using WiredScreen.Display;

namespace WiredScreen.App;

public enum AppThemePreference
{
    System,
    Light,
    Dark
}

public static class ThemeManager
{
    private sealed record UiSettingsDto(AppThemePreference Theme);

    private static string ResolveSettingsPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiredScreen", "ui-settings.json");
    }

    public static AppThemePreference? LoadLegacyLocalPreference()
    {
        try
        {
            string? repoRoot = OperatingSystem.IsWindows() ? DisplayTopologySnapshotService.TryFindRepoRoot() : null;
            if (string.IsNullOrWhiteSpace(repoRoot)) return null;
            string legacy = Path.Combine(repoRoot, ".local", "ui-settings.json");
            if (!File.Exists(legacy)) return null;
            var dto = JsonSerializer.Deserialize<UiSettingsDto>(File.ReadAllText(legacy));
            return dto?.Theme;
        }
        catch
        {
            return null;
        }
    }

    public static AppThemePreference LoadSavedPreference()
    {
        try
        {
            string path = ResolveSettingsPath();
            if (!File.Exists(path)) return AppThemePreference.System;
            var dto = JsonSerializer.Deserialize<UiSettingsDto>(File.ReadAllText(path));
            return dto?.Theme ?? AppThemePreference.System;
        }
        catch
        {
            return AppThemePreference.System;
        }
    }

    public static void SavePreference(AppThemePreference preference)
    {
        try
        {
            string path = ResolveSettingsPath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new UiSettingsDto(preference)));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
        }
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyTheme(AppThemePreference preference)
    {
        bool useDark = preference switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => IsSystemDarkMode()
        };

        var app = Application.Current;
        if (app is null) return;

        string uriStr = useDark
            ? "pack://application:,,,/WiredScreen.App;component/Themes/DarkTheme.xaml"
            : "pack://application:,,,/WiredScreen.App;component/Themes/LightTheme.xaml";

        var merged = app.Resources.MergedDictionaries;
        ResourceDictionary? existingTheme = merged.FirstOrDefault(d =>
            d.Source is not null &&
            (d.Source.OriginalString.Contains("LightTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
             d.Source.OriginalString.Contains("DarkTheme.xaml", StringComparison.OrdinalIgnoreCase)));

        var newDict = new ResourceDictionary { Source = new Uri(uriStr, UriKind.Absolute) };
        if (existingTheme is not null)
        {
            int idx = merged.IndexOf(existingTheme);
            merged[idx] = newDict;
        }
        else
        {
            merged.Insert(0, newDict);
        }
    }
}
