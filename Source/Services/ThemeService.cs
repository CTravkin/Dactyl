using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Dactyl.Services;

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public sealed class AppSettings
{
    private string _homePage = "Overview";
    public string HomePage
    {
        get => _homePage;
        set => _homePage = value is "Fingers" or "Reset" or "Log" ? value : "Overview";
    }

    public bool ShowHands { get; set; }
    public string Language { get; set; } = Strings.Auto;
    public AppThemeMode Theme { get; set; } = AppThemeMode.System;
}

public static class ThemeService
{
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string SettingsDir = Path.Combine(LocalData, "Dactyl");
    private static readonly string SettingsFile = Path.Combine(SettingsDir, "settings.json");

    public static AppSettings LoadSettings() => LoadSettings(SettingsFile, Path.Combine(LocalData, "BioKeyReset", "settings.json"));

    internal static AppSettings LoadSettings(string current, string legacy)
    {
        try
        {
            if (File.Exists(current))
                return Read(current);
            if (File.Exists(legacy))
            {
                var settings = Read(legacy);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(current)!);
                    File.Copy(legacy, current, overwrite: false);
                }
                catch (IOException) when (File.Exists(current))
                {
                    return Read(current);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep the previous preferences in memory if migration is blocked.
                }
                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore unreadable preferences without overwriting either file.
        }
        return new AppSettings();

        static AppSettings Read(string path) =>
            JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? throw new JsonException();
    }

    public static void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(SettingsDir);
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(SettingsFile, json);
    }

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
                return value != 0;
        }
        catch
        {
            // Default to dark if registry lookup fails.
        }
        return false;
    }

    public static bool ResolveIsLight(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => true,
        AppThemeMode.Dark => false,
        _ => IsSystemLightTheme()
    };

    public static void ApplyTheme(AppThemeMode mode, Window? targetWindow = null)
    {
        var isLight = ResolveIsLight(mode);
        var uri = new Uri(isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml", UriKind.Relative);

        if (Application.Current is { } app)
        {
            var dict = new ResourceDictionary { Source = uri };
            var merged = app.Resources.MergedDictionaries;
            if (merged.Count > 0)
                merged[0] = dict;
            else
                merged.Add(dict);
        }

        if (targetWindow is not null)
            ApplyWindowTitleBarTheme(targetWindow, isLight);
    }

    public static void ApplyWindowTitleBarTheme(Window window, bool isLight)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            int useDark = isLight ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch
        {
            // Safe to ignore on older Windows builds.
        }
    }
}
