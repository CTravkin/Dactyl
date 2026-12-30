using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class LocalizationTests
{
    private sealed class TemporarySettings : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("Dactyl-").FullName;
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    internal static void Run(Action<string, bool> test)
    {
        using (var temp = new TemporarySettings())
        {
            var profile = Path.Combine(temp.Root, "profile");
            var installed = ThemeService.ResolveSettingsFile(temp.Root, profile);
            test("Installed preferences use the current profile", installed == Path.Combine(profile, "Dactyl", "settings.json"));
            ThemeService.SaveSettings(new() { Language = "ru" }, installed);
            var marker = Path.Combine(temp.Root, "portable.ini");
            File.WriteAllText(marker, "");
            var portable = ThemeService.ResolveSettingsFile(temp.Root, profile);
            test("Portable defaults ignore installed preferences", portable == Path.Combine(temp.Root, "Data", "settings.json") &&
                ThemeService.LoadSettings(portable).Language == Auto && !File.Exists(portable));
            ThemeService.SaveSettings(new() { Language = "es" }, portable);
            File.Delete(marker);
            test("Portable and profile settings stay independent", ThemeService.LoadSettings(portable).Language == "es" &&
                ThemeService.LoadSettings(ThemeService.ResolveSettingsFile(temp.Root, profile)).Language == "ru");

            var path = Path.Combine(temp.Root, "settings.json");
            test("First launch uses defaults without creating a file", ThemeService.LoadSettings(path) is
                { Language: Auto, Theme: AppThemeMode.System, ShowHands: false, HomePage: "Overview" } && !File.Exists(path));

            File.WriteAllText(path, "{");
            test("Malformed preferences are left intact", ThemeService.LoadSettings(path).Language == Auto &&
                File.ReadAllText(path) == "{");

            File.WriteAllText(path, """{"Theme":2}""");
            test("Missing preferences use defaults", ThemeService.LoadSettings(path) is
                { Language: Auto, Theme: AppThemeMode.Dark, ShowHands: false, HomePage: "Overview" });

            File.WriteAllText(path, """{"Theme":99,"Language":null,"ShowHands":true,"HomePage":"Log"}""");
            test("Invalid theme and language cannot leave controls unselected", ThemeService.LoadSettings(path) is
                { Language: Auto, Theme: AppThemeMode.System, ShowHands: true, HomePage: "Log" });

            const string json = """{"Theme":2,"Language":"pt","ShowHands":true,"HomePage":"Fingers"}""";
            File.WriteAllText(path, json);
            test("Load saved Dactyl preferences", ThemeService.LoadSettings(path) is
                { Language: "pt", Theme: AppThemeMode.Dark, ShowHands: true, HomePage: "Fingers" } &&
                File.ReadAllText(path) == json);
        }
        test("Invalid home page falls back to overview", new[] { "Settings", "Other", "", null }
            .All(page => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(new { HomePage = page }))!.HomePage == "Overview"));
        test("Explicit language", Resolve("de", new("es-ES")) == "de" && Resolve("invalid", new("ru-RU")) == "ru");
        foreach (var (locale, code) in new Dictionary<string, string>
        {
            ["en-GB"] = "en", ["ru-RU"] = "ru", ["es-MX"] = "es", ["de-AT"] = "de",
            ["pt-BR"] = "pt", ["pt-PT"] = "pt", ["pt-AO"] = "pt",
            ["zh-CN"] = "zh-Hans", ["zh-SG"] = "zh-Hans", ["zh-Hans"] = "zh-Hans",
            ["zh-TW"] = "en", ["zh-HK"] = "en", ["fr-FR"] = "en", [""] = "en"
        })
            test($"Auto {locale}", Resolve(Auto, new(locale)) == code);

        static IEnumerable<string> Slots(string value) =>
            Regex.Matches(value, @"\{[^{}]+\}").Select(m => m.Value).Order();
        var english = Read("en");
        foreach (string code in Languages)
        {
            var catalog = Read(code);
            foreach (var prompt in new[] { "ErasePrompt", "OwnerPrompt" })
                test($"{code} {prompt} lines", catalog[prompt].Split('\n') is { Length: >= 2 } lines &&
                    lines.All(line => line.Length > 0 && line == line.Trim() && !line.EndsWith('.')));
            test($"{code} keys", catalog.Keys.ToHashSet().SetEquals(english.Keys));
            foreach (var (key, value) in catalog)
            {
                if (string.IsNullOrWhiteSpace(value) || !english.TryGetValue(key, out var original) ||
                    !Slots(value).SequenceEqual(Slots(original)))
                    test($"{code} invalid string {key}", false);
                try { _ = string.Format(value, 1, 2, 3, 4, 5); }
                catch (FormatException) { test($"{code} invalid format {key}", false); }
            }
        }
    }

    internal static void CheckWindow(MainWindow window, MainViewModel vm, Func<AppSettings?> saved, Action<string, bool> test)
    {
        var theme = vm.ThemeMode;
        vm.IsSettingsPage = true;
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        test($"{theme} no implicit storage read", vm.ChipCountText == "—" && vm.LastRead == "—" && vm.StorageHint == "");
        var picker = window.LanguagePicker;
        var home = window.HomePagePicker;
        test($"{theme} home page choices", (string)home.SelectedValue == "Overview" &&
            home.Items.Cast<ComboBoxItem>().Select(i => (string)i.Tag).SequenceEqual(new[] { "Overview", "Fingers", "Reset", "Log" }));
        test($"{theme} initial selection", (string)picker.SelectedValue == "en" && saved() == null);
        test($"{theme} choices", picker.Items.Cast<ComboBoxItem>().Select(i => (string)i.Tag)
            .SequenceEqual(Languages.Prepend(Auto)));
        vm.EnrolledFingers.Add(new() { SubFactor = 2 });
        _ = vm.RunIdentificationAsync(_ => Task.FromResult(new IdentificationResult(1, 2)));
        vm.UpdateChipDisplay(new() { Success = true, Response = new() { OutputBytes = new byte[8], BytesReturned = 8 } });
        var timestamp = vm.LastRead;
        // Keep the template attached so a language change reaches its live UIA peers.
        var viewport = window.SettingsScroll;
        viewport.ApplyTemplate();
        var bar = (ScrollBar)viewport.Template.FindName("PART_VerticalScrollBar", viewport);
        bar.ApplyTemplate();
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        var up = UIElementAutomationPeer.CreatePeerForElement(track.DecreaseRepeatButton);
        var down = UIElementAutomationPeer.CreatePeerForElement(track.IncreaseRepeatButton);
        foreach (string choice in Languages.Skip(1).Append(Auto).Append("en"))
        {
            picker.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, choice);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            var expected = Read(Resolve(choice, CultureInfo.CurrentUICulture));
            test($"{theme} {choice} localized scroll actions", expected.TryGetValue("PageUp", out var pageUp) &&
                expected.TryGetValue("PageDown", out var pageDown) && pageUp != pageDown &&
                up?.GetName() == pageUp && down?.GetName() == pageDown &&
                AutomationProperties.GetName(bar) == expected["VerticalScrollBar"] &&
                AutomationProperties.GetName(track.Thumb) == expected["VerticalScrollBar"]);
            test($"{theme} {choice} named page regions and lists",
                AutomationProperties.GetName(window.OverviewScroll) == expected["Overview"] &&
                AutomationProperties.GetName(window.Fingers.Viewport) == expected["Fingerprints"] &&
                AutomationProperties.GetName(window.MaintenanceScroll) == expected["Maintenance"] &&
                AutomationProperties.GetName(window.LogList) == expected["Log"] &&
                AutomationProperties.GetName(window.SettingsScroll) == expected["Settings"] &&
                AutomationProperties.GetName(window.FeatureList) == expected["Compatibility"]);
            test($"{theme} {choice} home page labels", window.HomePageLabel.Text == expected["HomePage"] &&
                home.Items.Cast<ComboBoxItem>().Select(i => (string)i.Content).SequenceEqual(
                    new[] { expected["Overview"], expected["Fingerprints"], expected["Maintenance"], expected["Log"] }));
            test($"{theme} {choice} settings", vm.Language == choice && saved()?.Language == choice &&
                saved()?.Theme == theme && window.LanguageLabel.Text == expected["Language"] &&
                (string)((ComboBoxItem)picker.Items[0]).Content == expected["Automatic"]);
            test($"{theme} {choice} live", vm.EnrolledFingers[0].Code == expected["WinBioCode"] + " 0x02" &&
                vm.EnrolledFingers[0].FingerName == expected["RightIndex"] &&
                vm.IdentifyStatusText.Contains(string.Format(expected["Match"], expected["RightIndex"])) &&
                vm.LastRead == timestamp && timestamp.Length == 8 && vm.ChipCountText == "—" &&
                vm.StorageHint == expected["CountUnconfirmed"] && vm.ChipCountDetail.Contains(string.Format(expected["UnknownFormat"], "")));
            vm.SetSensorInfo(new Native.WinBioNative.WINBIO_UNIT_SCHEMA { SensorSubType = 1 }, EnrollmentGuide.Create(3));
            test($"{theme} {choice} swipe reader", vm.TouchHint == expected["SwipeTestHint"] &&
                vm.SampleLabel == expected["SwipeCount"] && vm.SensorKind == expected["SwipeSensor"]);
            vm.SetSensorInfo(null);
            var dialog = new ConfirmationDialog(new BiometricDeviceInfo(), T("EraseTitle"), T("ErasePrompt"));
            test($"{theme} {choice} confirmation", (string)dialog.Accept.Content == expected["Yes"] &&
                (string)dialog.Decline.Content == expected["No"] && dialog.Decline.IsCancel &&
                dialog.Decline.IsDefault && !dialog.Accept.IsDefault && dialog.Prompt.Text == expected["ErasePrompt"]);
            dialog.Close();
        }
        vm.EnrolledFingers.Clear();
        var themes = window.ThemeSwitcher.Children.OfType<RadioButton>().ToArray();
        test($"{theme} system theme is first", themes.Select(button => (string)button.Content)
            .SequenceEqual(new[] { T("System"), T("Light"), T("Dark") }));
        test($"{theme} shared view selector", themes.Length == 3 && themes.All(button => button.Style == window.Fingers.ListView.Style));
        foreach (var mode in Enum.GetValues<AppThemeMode>().Where(mode => mode != theme).Append(theme))
        {
            themes.Single(button => (string)button.Content == T(mode.ToString()))
                .SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            test($"{theme} select {mode} theme", vm.ThemeMode == mode && saved()?.Theme == mode &&
                ThemeService.IsLight == ThemeService.ResolveIsLight(mode) &&
                themes.Count(button => button.IsChecked == true) == 1);
        }
        foreach (var page in new[] { "Fingers", "Reset", "Log", "Overview" })
        {
            home.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedValueProperty, page);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            var restored = new MainViewModel(saved()!, save: _ => { });
            test($"{theme} saved home page {page}", vm.IsSettingsPage && saved()?.HomePage == page &&
                restored.ActivePage == page && restored.ThemeMode == theme && restored.Language == "en");
        }
    }
}
