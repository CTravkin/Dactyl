using System.Windows;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class CompatibilityTests
{
    internal static void Run(MainWindow window, MainViewModel vm, Action<string, bool> test)
    {
        void Check(string name, bool result) => test($"{vm.ThemeMode} compatibility {name}", result);
        static BiometricDeviceInfo Reader(string instance, uint? unit = 3, bool vendor = false,
            string version = "6.0.20.1123", bool hardware = true) => new()
        {
            InstanceId = instance, DevicePath = "path-" + instance, DisplayName = "Reader", WinBioUnitId = unit,
            HardwareIds = hardware ? [@"ACPI\TEST"] : [], DriverVersion = version, SupportsSyna123Ioctls = vendor,
            VidPid = vendor ? instance.Split('\\')[1] : "—"
        };
        static FeatureAvailability State(BiometricDeviceInfo? device, bool admin = true, bool listed = true,
            bool disabled = false, bool serviceOff = false, bool oldWindows = false, byte[]? slots = null,
            ChipCountResult? reply = null, DriverOffer? offer = null, bool indicator = false,
            WbdiReading? reading = null, bool stopping = false, bool elevate = false) =>
            new(device, admin, !oldWindows, true, serviceOff, disabled, listed,
                (slots ?? []).Select(slot => new EnrolledFingerItem { UnitId = 3, IsCurrentUser = true, SubFactor = slot }),
                true, reply, offer, indicator: indicator, reading: reading, serviceStopping: stopping, needsElevation: elevate);
        static string? Reason(FeatureAvailability f, string key) => f.Rows.Single(row => row.Name == T(key)).Reason;
        void Apply(FeatureAvailability f)
        {
            vm.PublishFeatures(f);
            vm.CheckActivePage();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        }
        var previous = vm.Features;
        var generic = Reader(@"ACPI\TEST\1");
        var it = Reader(@"USB\VID_047D&PID_8054\A", vendor: true);
        var second = Reader(@"USB\VID_047D&PID_8054\B", vendor: true);
        var changed = Reader(it.InstanceId, vendor: true, version: "other");
        var oem = Reader(@"USB\VID_06CB&PID_00D6\C", vendor: true);
        var missing = State(null);
        Check("no device retains service", !missing.HasScanner && missing.CanService &&
            missing.Rows.Count(r => r.Available) == 1);
        var basic = State(generic);
        Check("non-USB hardware ID", generic.DeviceId == @"ACPI\TEST" && generic.VidPid == "—");
        Check("empty list allows enrollment", basic.Fingerprints && basic.CanTouch && !basic.Direct &&
            Reason(basic, "LogRecognition") == "NoPrints" && Reason(basic, "EnrollmentTitle") == null);
        Check("missing list independent of touch", State(generic, listed: false) is { Fingerprints: false, CanTouch: true });
        Check("missing hardware IDs", State(Reader("device", hardware: false)).Search == "NoHardwareId");
        Check("generic ID is present but unsuitable", State(new BiometricDeviceInfo
            { InstanceId = "id", DevicePath = "path", HardwareIds = [@"USB\Class_FF"] }).Search == "NoMatchingId");
        var pending = State(generic, slots: [3], stopping: true);
        var map = new HandMap();
        var tips = map.RightPalm.Children.OfType<System.Windows.Controls.Button>().ToArray();
        map.Populate([new() { SubFactor = 1 }], false, canEnroll: false);
        Check("existing fingers are inspectable while new enrollment is disabled",
            tips[0].IsEnabled && tips.Skip(1).All(tip => !tip.IsEnabled));
        map.Populate([new() { SubFactor = 1 }], false, canEnroll: true);
        Check("empty slots are restored with enrollment", tips.All(tip => tip.IsEnabled));
        var starting = State(Reader("starting", null), listed: false, stopping: true);
        Check("service stop at launch postpones WinBio without misreporting the reader",
            starting.HasScanner && !starting.Fingerprints && Reason(starting, "ListPrints") == "ServiceBusy");
        Check("service stopping permits browsing the snapshot", pending.Fingerprints &&
            Reason(pending, "ListPrints") == null);
        Check("service stopping preserves list but prevents new sessions", pending.Fingerprints &&
            !pending.CanTouch && !pending.CanRecognize && new[] { "EnrollmentTitle", "TestTitle", "DeleteFinger",
                "LogRecognition", "ReplaceTitle" }.All(key => Reason(pending, key) == "ServiceBusy"));
        Check("WinBio disabled", State(generic, disabled: true) is
            { CanTouch: false, Fingerprints: false, CanRestart: true, CanSearch: true, HasSensor: false });
        Check("disabled service", State(generic, serviceOff: true) is { CanService: false, CanTouch: false, CanSearch: true });
        Check("standard user", State(it, admin: false) is
            { CanService: false, CanTouch: true, Direct: false, CanRestart: false, CanSearch: true });
        Check("old Windows", !State(it, oldWindows: true).CanRestart);
        Check("unknown slot", Reason(State(it, slots: [0xFF]), "DeleteFinger") == "UnknownSlot");
        Check("duplicate slot", Reason(State(it, slots: [1, 1]), "DeleteFinger") == "UnknownSlot");
        Check("unnamed slots", Reason(State(it, slots: [0xF5]), "ReplaceTitle") == "NoNamedFinger" &&
            Reason(State(it, slots: [0xF5]), "DeleteFinger") == null);
        Check("offer required", Reason(State(it), "InstallDriver") == "NeedsOffer" &&
            Reason(State(it, offer: new("id", 1, "hw", "title", null, "", false)), "InstallDriver") == null);
        Check("OEM count not verified", State(oem).Direct && !State(oem).HasCounter);
        var package = new DriverOffer("id", 1, "hw", "title", null, "", false);
        var before = State(it, offer: package, indicator: true, elevate: true);
        var after = State(it, offer: package, indicator: true);
        string[] administrative = ["ManageService", "SoftTitle", "Indicator", "InstallDriver", "StorageCount", "EraseTitle", "OwnershipTitle"];
        var stopping = State(it, offer: package, slots: [3], indicator: true, stopping: true, elevate: true);
        Check("a pending service stop blocks another maintenance request, not the snapshot",
            stopping.Fingerprints && stopping.CanSearch && !stopping.CanService && !stopping.CanInstall &&
            !stopping.CanRestart && !stopping.CanRead && !stopping.Direct && !stopping.HasIndicator &&
            administrative.All(key => Reason(stopping, key) == "ServiceBusy") &&
            !stopping.Rows.Any(row => row.RequiresElevation));
        Check("pending stop also blocks direct reads on generic devices", !pending.CanRead &&
            Reason(State(it, stopping: true), "InstallDriver") == "NeedsOffer");
        Check("UAC actions stay available", before.Rows.Count(r => r.RequiresElevation) == administrative.Length &&
            administrative.All(key => before.Rows.Single(r => r.Name == T(key)) is { Available: true, RequiresElevation: true } row &&
                row.Status == T("WithElevation") && after.Rows.Single(r => r.Name == row.Name).Status == T("Available")));
        Check("Accessible row names follow availability", before.Rows.Concat(after.Rows)
            .All(row => row.ToString() == $"{row.Name} — {row.Status}"));
        Check("UAC does not hide blockers or change ordinary actions",
            Reason(State(it, elevate: true), "InstallDriver") == "NeedsOffer" &&
            !State(generic, elevate: true).Rows.Single(r => r.Name == T("EraseTitle")).RequiresElevation &&
            before.Rows.Single(r => r.Name == T("DriverSearch")).Status == T("Available"));
        Check("unavailable driver actions", !State(it, offer: package with { MissingTerms = true }).CanInstall &&
            !State(it, offer: package with { Interactive = true }).CanInstall && !State(it, admin: false, offer: package).CanInstall);
        Check("unverified drivers", !State(changed).HasCounter && State(changed).Direct);
        Check("vendor ID checked twice", !State(Reader(@"USB\VID_1234&PID_5678\X", vendor: true)).Direct);
        Check("zero is unconfirmed", Reason(State(it, reply: new() { Success = true }), "StorageCount") == "CountUnconfirmed");
        Check("two identical models", MainViewModel.Choices([it, second]).Select(c => c.Content).Distinct().Count() == 2);
        Check("selection by exact instance", MainViewModel.SelectReader([it, second], second, false) == second &&
            MainViewModel.SelectReader([second], it, false) == null && MainViewModel.SelectReader([it, it], it, false) == null);
        Check("changed profile is present but not the same target",
            MainViewModel.InstancePresent([changed], it.InstanceId.ToLowerInvariant()) &&
            !MainViewModel.InstancePresent([second], it.InstanceId) &&
            !DeviceDiscoveryService.SameReader(it, changed));
        Check("driver change after install only", MainViewModel.SelectReader([changed], it, false) == null &&
            MainViewModel.SelectReader([changed], it, true) == changed &&
            MainViewModel.SelectReader([second], it, true) == null);
        Check("single automatic selection", MainViewModel.SelectReader([generic], null, false) == generic);
        Apply(State(it, slots: [1]));
        vm.NavigateCommand.Execute("Fingers");
        Check("supported actions and navigation", vm.IsFingersPage &&
            window.MaintenanceActions.Visibility == Visibility.Visible && window.OwnershipAction.Visibility == Visibility.Visible &&
            window.MemoryCount.Visibility == Visibility.Visible &&
            window.FingersNav.Visibility == Visibility.Visible && window.ResetNav.Visibility == Visibility.Visible);
        Apply(basic);
        Check("standard reader hides only vendor controls", vm.IsFingersPage &&
            window.MaintenanceActions.Visibility == Visibility.Collapsed && window.OwnershipAction.Visibility == Visibility.Collapsed &&
            window.MemoryCount.Visibility == Visibility.Collapsed &&
            window.MemoryCard.Visibility == Visibility.Visible);
        Check("no indicator without capability", !basic.HasIndicator && basic.CanRead);
        var light = State(generic, indicator: true);
        Apply(light);
        Check("WBDI independent of vendor protocol", light.HasIndicator && !light.Direct && !light.HasCounter &&
            window.ReadScannerButton.Visibility == Visibility.Visible && window.IndicatorRow.Visibility == Visibility.Visible &&
            window.IndicatorRead.Visibility == Visibility.Visible && window.LightSwitch.Visibility == Visibility.Collapsed);
        Check("WBDI unavailable without rights", State(generic, admin: false, indicator: true) is
            { CanRead: false, HasIndicator: false });
        Check("no WBDI without sensor", !State(generic, disabled: true, indicator: true).HasIndicator);
        Check("WBDI capability takes precedence", !State(generic, indicator: true,
            reading: new("1.0", false)).HasIndicator);
        Check("WBDI retry on invalid GET", Reason(State(generic, indicator: true,
            reading: new("1.0", true)), "Indicator") == "IndicatorReadFailed");
        foreach (bool enabled in new[] { false, true })
        {
            vm.SetReading(new("1.0", true, enabled));
            Apply(light);
            Check($"WBDI switch {enabled}", window.IndicatorRead.Visibility == Visibility.Collapsed &&
                window.LightSwitch.Visibility == Visibility.Visible && window.LightSwitch.IsChecked == enabled &&
                (string)window.LightSwitch.Content == T(enabled ? "IndicatorOn" : "IndicatorOff") &&
                (string)window.LightSwitch.ToolTip == T("IndicatorTip") && vm.WbdiVersion == "1.0");
        }
        vm.SetReading(null);
        Apply(State(Reader("pnp", null)));
        Check("WBDI state cleared", window.IndicatorRow.Visibility == Visibility.Collapsed && !vm.HasWbdi &&
            !vm.IndicatorKnown && !vm.IndicatorCommand.CanExecute(null));
        Check("PnP-only fallback", vm.IsOverviewPage && window.FingersNav.Visibility == Visibility.Collapsed &&
            window.HelloCount.Visibility == Visibility.Collapsed && window.MemoryCard.Visibility == Visibility.Collapsed &&
            window.DriverCard.Visibility == Visibility.Visible && window.ResetNav.Visibility == Visibility.Visible);
        vm.NavigateCommand.Execute("Reset");
        Check("PnP navigation", vm.IsResetPage);
        Apply(missing);
        Check("reader lost", vm.IsOverviewPage && window.ResetNav.Visibility == Visibility.Collapsed &&
            window.ReaderPicker.Visibility == Visibility.Collapsed && !vm.NavigateCommand.CanExecute("Fingers"));
        Apply(previous);
    }
}
