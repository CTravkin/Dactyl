using System.Windows;
using System.Windows.Threading;
using BioKeyReset.Models;
using BioKeyReset.Services;
using BioKeyReset.ViewModels;

namespace BioKeyReset.Diagnostics;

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
            ChipCountResult? reply = null, DriverOffer? offer = null) =>
            new(device, admin, !oldWindows, true, serviceOff, disabled, listed,
                (slots ?? []).Select(slot => new EnrolledFingerItem { UnitId = 3, IsCurrentUser = true, SubFactor = slot }),
                true, reply, offer);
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
        Check("missing hardware IDs", !State(Reader("device", hardware: false)).CanSearch);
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
        Check("unavailable driver actions", !State(it, offer: package with { MissingTerms = true }).CanInstall &&
            !State(it, offer: package with { Interactive = true }).CanInstall && !State(it, admin: false, offer: package).CanInstall);
        Check("unverified drivers", !State(changed).HasCounter && State(changed).Direct);
        Check("vendor ID checked twice", !State(Reader(@"USB\VID_1234&PID_5678\X", vendor: true)).Direct);
        Check("zero is unconfirmed", Reason(State(it, reply: new() { Success = true }), "StorageCount") == "CountUnconfirmed");
        Check("two identical models", MainViewModel.Choices([it, second]).Select(c => c.Content).Distinct().Count() == 2);
        Check("selection by exact instance", MainViewModel.SelectReader([it, second], second, false) == second &&
            MainViewModel.SelectReader([second], it, false) == null && MainViewModel.SelectReader([it, it], it, false) == null);
        Check("driver change after install only", MainViewModel.SelectReader([changed], it, false) == null &&
            MainViewModel.SelectReader([changed], it, true) == changed &&
            MainViewModel.SelectReader([second], it, true) == null);
        Check("single automatic selection", MainViewModel.SelectReader([generic], null, false) == generic);
        Apply(State(it, slots: [1]));
        vm.NavigateCommand.Execute("Fingers");
        Check("supported actions and navigation", vm.IsFingersPage &&
            window.MaintenanceActions.Visibility == Visibility.Visible && window.MemoryCount.Visibility == Visibility.Visible &&
            window.FingersNav.Visibility == Visibility.Visible && window.ResetNav.Visibility == Visibility.Visible);
        Apply(basic);
        Check("standard reader hides only vendor controls", vm.IsFingersPage &&
            window.MaintenanceActions.Visibility == Visibility.Collapsed && window.MemoryCount.Visibility == Visibility.Collapsed &&
            window.MemoryCard.Visibility == Visibility.Visible);
        Apply(State(Reader("pnp", null)));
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
