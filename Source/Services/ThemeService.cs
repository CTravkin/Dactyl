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
    private string _language = Strings.Auto;
    public string Language { get => _language; set => _language = Strings.Normalize(value); }
    private AppThemeMode _theme;
    public AppThemeMode Theme { get => _theme; set => _theme = Enum.IsDefined(value) ? value : AppThemeMode.System; }
}

public static class ThemeService
{
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly string SettingsFile = ResolveSettingsFile(AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static string ResolveSettingsFile(string appDirectory, string localAppData) =>
        File.Exists(Path.Combine(appDirectory, "portable.ini"))
            ? Path.Combine(appDirectory, "Data", "settings.json")
            : Path.Combine(localAppData, "Dactyl", "settings.json");

    public static AppSettings LoadSettings() => LoadSettings(SettingsFile);

    internal static AppSettings LoadSettings(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Keep unreadable settings intact until the user changes a preference.
        }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings) => SaveSettings(settings, SettingsFile);

    internal static void SaveSettings(AppSettings settings, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                JsonSerializer.Serialize(output, settings, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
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

    internal static bool IsLight { get; private set; }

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
            IsLight = isLight;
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
