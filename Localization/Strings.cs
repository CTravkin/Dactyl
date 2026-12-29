global using static BioKeyReset.Strings;
using System.Globalization;
using System.Text.Json;
using System.Windows;

namespace BioKeyReset;

internal static class Strings
{
    internal const string Auto = "auto";
    internal static readonly string[] Languages = ["en", "ru", "es", "de", "pt", "zh-Hans"];
    private static readonly Dictionary<string, string> English = Read("en");
    private static Dictionary<string, string> _active = English;
    internal static string LanguageCode { get; private set; } = "en";

    internal static string Normalize(string? choice) =>
        Languages.FirstOrDefault(code => code.Equals(choice, StringComparison.OrdinalIgnoreCase)) ?? Auto;

    internal static string Resolve(string? choice, CultureInfo system)
    {
        var selected = Normalize(choice);
        if (selected != Auto) return selected;
        // Traditional Chinese has no translation here. Do not silently switch scripts.
        for (var culture = system; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (culture.Name is "zh-Hant" or "zh-TW" or "zh-HK" or "zh-MO" or "zh-CHT") return "en";
            if (culture.Name is "zh-CN" or "zh-SG" or "zh-CHS" or "zh") return "zh-Hans";
            if (Languages.Contains(culture.Name)) return culture.Name;
        }
        return "en";
    }

    internal static Dictionary<string, string> Read(string code)
    {
        using var stream = typeof(Strings).Assembly.GetManifestResourceStream($"BioKeyReset.Localization.{code}.json")
            ?? throw new InvalidOperationException($"Missing language resource: {code}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    internal static void Apply(string? choice)
    {
        var code = Resolve(choice, CultureInfo.CurrentUICulture);
        _active = code == "en" ? English : Read(code);
        LanguageCode = code;
        if (Application.Current is { } app)
        {
            foreach (var key in English.Keys)
                app.Resources["Loc." + key] = T(key);
        }
    }

    internal static string T(string key) => _active.TryGetValue(key, out var value) ? value : English[key];

    internal static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);
}
