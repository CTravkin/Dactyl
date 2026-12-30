using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

// Ohne Fingerabdruckleser, Änderungen am Dienst oder Schreibzugriff auf Einstellungen.
internal static class RegressionTests
{
    internal static void Run(Action<string, bool, string> check)
    {
        void Test(string name, bool result) => check(name, result, result ? "OK" : "Failed");
        MaintenanceTests.Run(Test);
        string[] names = ["Right thumb", "Right index finger", "Right middle finger", "Right ring finger",
            "Right little finger", "Left thumb", "Left index finger", "Left middle finger",
            "Left ring finger", "Left little finger"];
        for (int i = 0; i < 10; i++)
        {
            Test($"Finger {i + 1}", WinBioNative.GetSubFactorName((byte)(i + 1)) == names[i]);
            Test($"Slot 0x{0xF5 + i:X2}", WinBioNative.GetSubFactorName((byte)(0xF5 + i)) ==
                $"Fingerprint {i + 1}");
        }
        var full = Enumerable.Range(0xF5, 10).Select(i => new EnrolledFingerItem { SubFactor = (byte)i }).ToArray();
        Test("Anonymous slots", WinBioService.ChooseSlot(full, 0) == 0 && WinBioService.ChooseSlot(full.Skip(1), 0) == 0xF5 &&
            WinBioService.ChooseSlot(full.Where(i => i.SubFactor != 0xFC), 0) == 0xFC);
        Test("Anatomical slots", WinBioService.ChooseSlot([new() { SubFactor = 6 }], 6) == 0 &&
            WinBioService.ChooseSlot(full, 6) == 6 && WinBioService.ChooseSlot([], 0xFF) == 0);
        Test("Distinct scan errors", new IdentificationResult(Status: WinBioNative.WINBIO_E_BAD_CAPTURE).Message == T("BadCapture")
            && new IdentificationResult(Status: WinBioNative.WINBIO_E_NO_MATCH).Message == T("NoMatch"));
        TestEnrollment(Test);
        Test("Wildcard/unknown", !WinBioNative.IsFingerSlot(0xFF) && !WinBioNative.IsFingerSlot(0) &&
            !WinBioNative.IsFingerSlot(0xF4) && WinBioNative.GetSubFactorName(0x40) == "Slot 0x40");
        Test("SDK HRESULTs", WinBioNative.WINBIO_E_DATABASE_BAD_INDEX_VECTOR == unchecked((int)0x80098022) &&
            WinBioNative.WINBIO_E_INCORRECT_SENSOR_POOL == unchecked((int)0x80098025) &&
            WinBioNative.WINBIO_E_DEADLOCK_DETECTED == unchecked((int)0x80098040) &&
            WinBioNative.WINBIO_E_NO_PREBOOT_IDENTITY == unchecked((int)0x80098041) &&
            WinBioNative.FormatHResult(unchecked((int)0x80098027)).Contains("INVALID_SENSOR_MODE") &&
            WinBioNative.FormatHResult(unchecked((int)0x80098033)).Contains("CONFIGURATION_FAILURE"));

        var a = new WinBioNative.WINBIO_UNIT_SCHEMA { UnitId = 1, DeviceInstanceId = "A", PoolType = 1, BiometricFactor = 8 };
        var b = new WinBioNative.WINBIO_UNIT_SCHEMA { UnitId = 2, DeviceInstanceId = "B", PoolType = 1, BiometricFactor = 8 };
        Test("Unit reorder", WinBioService.MatchUnit("a", [b, a])?.UnitId == 1);
        Test("Unit missing", WinBioService.MatchUnit("A", [b]) is null && WinBioService.MatchUnit("", []) is null);
        Test("Unit ambiguous", WinBioService.MatchUnit("A", [a, a]) is null &&
            WinBioService.MatchUnit("A", [a, b with { UnitId = 1 }]) is null);
        Test("Private pool", WinBioService.MatchUnit("A", [a with { PoolType = 2 }]) is null);
        var device = new BiometricDeviceInfo { InstanceId = "A", DevicePath = "private-id" };
        Test("Device path", !DeviceDiscoveryService.SameReader(device, new() { InstanceId = "A", DevicePath = "other" }));
        Test("Diagnostic redaction", !device.DiagnosticSummary.Contains("private-id"));
        Test("Model boundary", !SynapticsIoctls.IsSyna123Supported(@"USB\VID_047D&PID_80540\fake"));

        const string sid = "S-1-5-18", other = "S-1-5-19";
        var account = new SecurityIdentifier(sid);
        var bytes = new byte[account.BinaryLength];
        account.GetBinaryForm(bytes, 0);
        var id = WinBioNative.WINBIO_IDENTITY.FromSidBytes(bytes);
        Test("Identity", WinBioService.SameSid(id, sid) && !WinBioService.SameSid(id, other) &&
            !WinBioService.SameSid(WinBioNative.WINBIO_IDENTITY.Wildcard(), sid));
        EnrolledFingerItem[] list = [new() { UnitId = 1, SubFactor = 0xF5, AccountSid = sid, IsCurrentUser = true }];
        Test("Enrollment scope", WinBioService.HasSlot(list, 1, 0xF5, sid) &&
            !WinBioService.HasSlot(list, 2, 0xF5, sid) && !WinBioService.HasSlot(list, 1, 0xF5, other) &&
            !WinBioService.HasSlot(list, 1, 0xF6, sid) && !WinBioService.HasSlot([], 1, 0xF5, sid));

        static byte[] Pair(uint first, uint second) => [.. BitConverter.GetBytes(first), .. BitConverter.GetBytes(second)];
        foreach (var version in new[] { "6.0.20.1123", "6.0.25.1123", "unknown" })
        {
            Test($"Count {version}", SynapticsIoctls.DescribeCountResponse(Pair(8, 0), 8, version).Contains("Unverified") &&
                SynapticsIoctls.DescribeCountResponse(Pair(0, 0), 8, version).Contains("Unverified") &&
                SynapticsIoctls.DescribeCountResponse(Pair(0, 0x80098003), 8, version).Contains("UNKNOWN_ID") &&
                SynapticsIoctls.DescribeCountResponse(Pair(2, 0x80098003), 8, version).Contains("UNKNOWN_ID") &&
                SynapticsIoctls.DescribeCountResponse([0, 0], 8, version).Contains("Invalid response length"));
        }
        const string instance = @"USB\VID_047D&PID_8054\sample";
        var restart = SensorDevice.RestartCommand(instance);
        Test("PnP restarts only the selected instance", restart.ArgumentList.SequenceEqual(["/restart-device", instance]) &&
            restart.FileName == System.IO.Path.Combine(Environment.SystemDirectory, "pnputil.exe") &&
            !restart.UseShellExecute && restart.CreateNoWindow);
        foreach (string invalid in new[] { "", "*", "/deviceid", "/reboot" })
        {
            bool rejected = false;
            try { SensorDevice.RestartCommand(invalid); }
            catch (InvalidOperationException) { rejected = true; }
            Test("Reject invalid PnP target " + invalid, rejected);
        }
        Test("PnP status flags", SensorDevice.StatusKey(8, 0) == "Running" &&
            SensorDevice.StatusKey(8, 22) == "Running" && SensorDevice.StatusKey(0, 0) == "NotReady" &&
            SensorDevice.StatusKey(0x408, 22) == "SensorDisabled" && SensorDevice.StatusKey(0x408, 10) == "Error" &&
            SensorDevice.StatusKey(0x108, 0) == "SensorReboot" && SensorDevice.Status("") == "Unknown");
        Test("PnP restart result", SensorDevice.RestartError(0) == null && SensorDevice.RestartError(3010) == "SensorReboot" &&
            SensorDevice.RestartError(5) == "Denied" && SensorDevice.RestartError(1) == "SensorFailed");
        Test("Observed storage 4-5-4", new[] { 4, 5, 4 }.All(count => Counter(count).ReportedCount == count));
        Test("Storage other driver", Counter(4, "6.0.25.1123").ReportedCount == null);
        Test("Storage other model", Counter(4, model: "VID_06CB&PID_00D6").ReportedCount == null);
        Test("Storage invalid responses", Counter(11).ReportedCount == null && Counter(-1).ReportedCount == null &&
            Counter(5, status: 1).ReportedCount == null && Counter(4, length: 4).ReportedCount == null &&
            Counter(4, status: 0x80098003).ReportedCount == null);
        Test("Zero cannot confirm erasure", Counter(0).ReportedCount == null &&
            MainViewModel.EraseOutcome(Counter(0)).Contains(T("EraseUnconfirmed")) &&
            MainViewModel.EraseOutcome(Counter(4)) == F("Remaining", 4));
        DriverUpdateTests.Run(Test);
        Test("Contradictory fingerprint unit rejected", WinBioService.MatchUnit("A",
            [a with { BiometricFactor = 2 }]) == null);
        Test("Duplicate reader cannot be auto-selected",
            MainViewModel.SelectReader([device, device], null, false) == null);
        Test("Serial component cannot override the hardware family",
            SynapticsIoctls.ClassifyModel(@"USB\VID_06CB&PID_00D6\VID_047D&PID_8054", out _, out _).Contains("OEM"));
        WbdiTests.Run(Test);

        foreach (uint wait in new[] { Kernel32Native.WAIT_TIMEOUT, uint.MaxValue, Kernel32Native.WAIT_OBJECT_0 })
        {
            var io = new PendingIo(wait);
            var result = SynapticsIoctlService.SendIoctl(IntPtr.Zero, 0, 8, 1, io);
            Test($"Pending IO {wait}", io.Finished && (wait == 0
                ? result.Success && result.OutputBytes[0] == 42 && !io.Cancelled
                : !result.Success && io.Cancelled));
        }

        foreach (bool running in new[] { true, false })
        {
            int restores = 0;
            int value = WbioServiceController.WithServiceStopped(() => (true, running, ""), () => 42,
                () => { restores++; return (true, ""); });
            Test($"Service running={running}", value == 42 && restores == (running ? 1 : 0));
        }
        bool restored = false, called = false;
        try
        {
            WbioServiceController.WithServiceStopped(() => (false, true, "timeout"), () => called = true,
                () => { restored = true; return (true, ""); });
        }
        catch (InvalidOperationException ex) when (ex.Message == "timeout") { }
        Test("Stop timeout", restored && !called);
        bool bothErrors = false;
        try
        {
            WbioServiceController.WithServiceStopped<int>(() => (true, true, ""),
                () => throw new InvalidOperationException("open"), () => (false, "restart"));
        }
        catch (InvalidOperationException ex) { bothErrors = ex.Message.Contains("open") && ex.Message.Contains("restart"); }
        Test("Open + restore failure", bothErrors);
        TestServiceActions(Test);
        LocalizationTests.Run(Test);
        JournalTests.Run(Test);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LifecycleTests.Run(Test);
        EnrollmentTests.Run(Test);
        TestWindow(Test);
    }

    private static ChipCountResult Counter(int count, string version = "6.0.20.1123",
        string model = "VID_047D&PID_8054", uint status = 0, uint length = 8) => new()
    {
        Success = true, VidPid = model, DriverVersion = version,
        Response = new() { Success = true, BytesReturned = length,
            OutputBytes = [.. BitConverter.GetBytes(count), .. BitConverter.GetBytes(status)] }
    };

    private sealed class Steps : List<EnrollmentProgress>, IProgress<EnrollmentProgress>
    {
        public TaskCompletionSource Review { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Report(EnrollmentProgress step)
        {
            Add(step);
            if (step.Ready) Review.TrySetResult();
        }
    }

    private static void TestEnrollment(Action<string, bool> test)
    {
        var steps = new Steps();
        var guide = EnrollmentGuide.Create(9, 4, 2, 1, 1, 1);
        test("Sensor-based touch suggestions", Enumerable.Range(0, 10).Select(guide.Hint).SequenceEqual(
            ["TouchCenter", "LiftCenter", "LiftCenter", "LiftCenter", "TouchTip", "TouchTip",
             "TouchBase", "TouchLeft", "TouchRight", "LiftFinger"]));
        test("Another reader uses its own distribution", EnrollmentGuide.Create(3, 1, 0, 0, 0, 2).Hint(1) == "TouchRight");
        test("Invalid sensor requirements fall back safely", EnrollmentGuide.Create(-1) == default &&
            EnrollmentGuide.Create(int.MaxValue) == default && EnrollmentGuide.Create(9, 4, 2, 1, 1, 2) ==
            EnrollmentGuide.Create(9) && EnrollmentGuide.Create(9, 10, -1).Hint(1) == "LiftFinger");
        var samples = new Queue<int>([WinBioNative.WINBIO_I_MORE_DATA, WinBioNative.WINBIO_E_BAD_CAPTURE,
            WinBioNative.WINBIO_I_MORE_DATA, WinBioNative.S_OK]);
        var percentages = new Queue<int?>([null, 47]);
        WinBioService.Collect(samples.Dequeue, percentages.Dequeue, steps, Task.CompletedTask, default, guide);
        test("Estimated progress, retry, native progress and early finish", steps.SequenceEqual([
            new EnrollmentProgress(0, "TouchCenter", false, 0, 9), new(1, "LiftCenter", false, 11, 9),
            new(1, "BadCapture", false, 11, 9), new(2, "LiftCenter", false, 47, 9),
            new(3, "CaptureComplete", true, 100)]));
        steps.Clear();
        samples = new([WinBioNative.WINBIO_I_MORE_DATA, WinBioNative.WINBIO_I_MORE_DATA,
            WinBioNative.WINBIO_I_MORE_DATA, WinBioNative.S_OK]);
        WinBioService.Collect(samples.Dequeue, () => null, steps, Task.CompletedTask, default, EnrollmentGuide.Create(2));
        test("Sample hint is not a limit", steps.SequenceEqual([
            new EnrollmentProgress(0, "Touch", false, 0, 2), new(1, "LiftFinger", false, 50, 2),
            new(2, "LiftFinger"), new(3, "LiftFinger"), new(4, "CaptureComplete", true, 100)]));
        steps.Clear();
        using var cancel = new CancellationTokenSource();
        var approval = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Run(() => WinBioService.Collect(() => WinBioNative.S_OK,
            () => null, steps, approval.Task, cancel.Token), cancel.Token);
        test("Explicit enrollment approval", steps.Review.Task.Wait(TimeSpan.FromSeconds(3)) && !worker.IsCompleted);
        cancel.Cancel();
        try { worker.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        test("Canceled before commit", worker.IsCanceled);

        steps.Clear();
        var results = new Queue<int>([WinBioNative.WINBIO_I_MORE_DATA, WinBioNative.WINBIO_E_BAD_CAPTURE, WinBioNative.S_OK]);
        WinBioService.Collect(results.Dequeue, () => 35, steps, Task.CompletedTask, default);
        test("Rejected touch does not advance progress", steps.SequenceEqual([
            new EnrollmentProgress(1, "LiftFinger", false, 35), new(1, "BadCapture", false, 35),
            new(2, "CaptureComplete", true, 100)]));
        steps.Clear();
        try { WinBioService.Collect(() => WinBioNative.WINBIO_E_DUPLICATE_ENROLLMENT, () => null,
            steps, Task.CompletedTask, default); }
        catch (WinBioFailure ex) when (EnrollmentDialog.FailureText(ex) == T("SlotChanged"))
        {
            test("Duplicate stops before review", steps.Count == 0);
            return;
        }
        test("Duplicate stops before review", false);
    }

    private static void TestServiceActions(Action<string, bool> test)
    {
        string calls = "";
        string Run(uint expected, bool running = true, bool stopOk = true, bool startOk = true)
        {
            calls = "";
            try
            {
                WbioServiceController.StartOrRestart(expected,
                    () => { calls += "stop "; return (stopOk, running, "stop failed"); },
                    () => { calls += "start"; return (startOk, "start failed"); });
                return "";
            }
            catch (InvalidOperationException ex) { return ex.Message; }
        }

        const uint running = AdvApi32Native.SERVICE_RUNNING, stopped = AdvApi32Native.SERVICE_STOPPED;
        test("Start never stops", Run(stopped) == "" && calls == "start");
        test("Start failure", Run(stopped, startOk: false) == "start failed" && calls == "start");
        test("Restart order", Run(running) == "" && calls == "stop start");
        test("Restart lost race", Run(running, running: false) == T("ServiceChanged") && calls == "stop ");
        test("Restart restores on timeout", Run(running, stopOk: false) == "stop failed" && calls == "stop start");
        test("Restart reports failure", Run(running, startOk: false).Contains("start failed") && calls == "stop start");
        test("No action during transition", Run(AdvApi32Native.SERVICE_START_PENDING) == T("ServiceBusy") && calls == "");
    }

    private static bool CenteredTipPlus(double width)
    {
        var hands = new HandMap();
        hands.Populate([], picking: true);
        foreach (var palm in new[] { hands.LeftPalm, hands.RightPalm })
        {
            var tips = palm.Children.OfType<System.Windows.Controls.Button>().ToArray();
            if (tips.Length != 5) return false;
            for (int i = 0; i < tips.Length; i++)
            {
                hands.Select((byte)((palm == hands.LeftPalm ? 6 : 1) + i));
                hands.InvalidateMeasure();
                hands.Measure(new Size(width, double.PositiveInfinity));
                hands.Arrange(new Rect(0, 0, width, hands.DesiredSize.Height));
                hands.UpdateLayout();
                if (tips[i].Content is not System.Windows.Controls.Border { Child: System.Windows.Shapes.Path plus } circle ||
                    plus.Visibility != Visibility.Visible || circle.ActualWidth <= 0 || plus.ActualWidth <= 0) return false;
                var bounds = plus.Data.Bounds;
                var center = plus.TranslatePoint(new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2), hands);
                var target = circle.TranslatePoint(new Point(circle.ActualWidth / 2, circle.ActualHeight / 2), hands);
                if ((center - target).Length > 0.01) return false;
            }
        }
        return true;
    }

    private static void TestWindow(Action<string, bool> test)
    {
        foreach (var theme in new[] { AppThemeMode.Light, AppThemeMode.Dark })
        {
            ThemeService.ApplyTheme(theme);
            test($"{theme} centered fingertip markers on page", CenteredTipPlus(452));
            test($"{theme} centered fingertip markers in wizard", CenteredTipPlus(404));
            AppSettings? saved = null;
            var window = new MainWindow(new AppSettings { Theme = theme, Language = "en" },
                settings => saved = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
                    System.Text.Json.JsonSerializer.Serialize(settings)));
            var vm = (MainViewModel)window.DataContext;
            LocalizationTests.CheckWindow(window, vm, () => saved, test);
            OverviewTests.Run(window, vm, test);
            CompatibilityTests.Run(window, vm, test);
            using var identity = WindowsIdentity.GetCurrent();
            test($"{theme} maintenance controls request elevation only for standard users",
                Elevation.GetShowShield(window.ServiceButton) == !vm.IsAdmin &&
                Elevation.GetShowShield(window.SensorButton) == !vm.IsAdmin &&
                Elevation.GetShowShield(window.ReadScannerButton) == !vm.IsAdmin &&
                !Elevation.GetShowShield(window.RefreshButton) && !Elevation.GetShowShield(window.TouchButton));
            test($"{theme} account", vm.AccountName == identity.Name && window.AccountLabel.Text == identity.Name);
            foreach (uint state in new[] { AdvApi32Native.SERVICE_STOPPED, AdvApi32Native.SERVICE_RUNNING,
                         AdvApi32Native.SERVICE_STOP_PENDING, AdvApi32Native.SERVICE_START_PENDING, 0u })
            {
                vm.SetServiceStatus(state, AdvApi32Native.StateLabel(state));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                string expected = state switch { 1 => "Start", 4 => "Restart", _ => "" };
                test($"{theme} service {state}", (string)window.ServiceButton.Content == expected &&
                    window.ServiceButton.Visibility == (expected.Length > 0 && vm.CanRequestMaintenance ? Visibility.Visible : Visibility.Collapsed) &&
                    vm.ServiceCommand.CanExecute(null) == (vm.CanRequestMaintenance && expected.Length != 0));
            }
            vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
            vm.ActivePage = "Fingers";
            foreach (string message in new[] { "Wait", "Match", "Cancel", "Error", "" })
            {
                vm.IdentifyStatusText = message;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                test($"{theme} panel '{message}'", window.Fingers.Status.Visibility == Visibility.Visible &&
                    window.Fingers.Status.Text == message);
            }
            test($"{theme} list by default", vm.ShowList && window.Fingers.Details.Visibility == Visibility.Collapsed);
            var account = window.Fingers.Account;
            test($"{theme} fingerprint account", (string)account.Content == identity.Name &&
                account.Style == window.FindResource("AccountLine") && window.AccountCaption.Text == T("Account"));
            test($"{theme} window icon", window.Icon is { Width: > 0, Height: > 0 });
            window.Fingers.HandsView.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            test($"{theme} hand preference", saved?.ShowHands == true && new MainViewModel(saved).ShowHands);
            window.Fingers.ListView.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
            test($"{theme} list selection", vm.ShowList && !vm.ShowHands && saved?.ShowHands == false);
            var wizard = new EnrollmentDialog(new WinBioService((_, _) => { }), new() { WinBioUnitId = 1 }, vm.AccountName,
                [new() { SubFactor = 6, UnitId = 1, AccountSid = WinBioService.CurrentSid, IsCurrentUser = true }, new() { SubFactor = 0xF5 }], 2);
            test($"{theme} enrollment account", wizard.Account.Style == account.Style && (string)wizard.Account.Content == identity.Name);
            var item = new EnrolledFingerItem { SubFactor = 6 };
            var confirm = ConfirmationDialog.DeleteDialog(item, identity.Name);
            test($"{theme} deletion account", confirm.Account.Style == account.Style && (string)confirm.Account.Content == identity.Name &&
                confirm.Account.Visibility == Visibility.Visible && confirm.ReaderLine.Visibility == Visibility.Collapsed &&
                confirm.PrintCard.DataContext == item && confirm.Decline.IsDefault && !confirm.Accept.IsDefault);
            confirm.Close();
            test($"{theme} preselected finger", wizard.Picker.SelectedIndex == 2 &&
                wizard.Picker.Items.Groups?.Count == 3 && !wizard.Started &&
                wizard.Hint.Text == F("StartPrintHint", T("BeginCapture")) && wizard.StageLabel.Text == T("PickFinger"));
            wizard.Picker.SelectedIndex = 6;
            test($"{theme} replacement requires confirmation", (string)wizard.Primary.Content == T("Replace") &&
                wizard.Hint.Text == T("ReplaceHint") && !wizard.Started);
            var replace = ConfirmationDialog.DeleteDialog(item, identity.Name, replace: true);
            test($"{theme} replacement warning", replace.Title == T("DeleteToReplace") &&
                replace.PrintCard.DataContext == item && replace.Prompt.Text == T("ReplaceWarning") &&
                replace.Decline.IsDefault && !replace.Accept.IsDefault && (string)replace.Accept.Content == T("Replace"));
            replace.Close();
            wizard.Picker.SelectedIndex = 0;
            test($"{theme} unassigned finger", wizard.Primary.IsEnabled && wizard.Hint.Text == F("ChoosePrintHint", T("BeginCapture")) &&
                wizard.Title == T("EnrollmentTitle") && wizard.Touches.Visibility == Visibility.Collapsed);
            wizard.Close();
            var numbered = Enumerable.Range(0xF5, 10).Select(i => new EnrolledFingerItem { SubFactor = (byte)i }).ToArray();
            var restricted = new EnrollmentDialog(new WinBioService((_, _) => { }), new(), vm.AccountName, numbered, 0);
            test($"{theme} enrollment needs a finger when numbers are full", !restricted.Primary.IsEnabled &&
                restricted.Hint.Text == T("NoNumbers"));
            restricted.Picker.SelectedIndex = 1;
            test($"{theme} enrollment hint follows finger choice", restricted.Primary.IsEnabled && !restricted.Started &&
                restricted.Hint.Text == F("StartPrintHint", T("BeginCapture")));
            restricted.Close();
            var v = typeof(MainViewModel).Assembly.GetName().Version!;
            test($"{theme} version", vm.AppVersion == $"{v.ToString(3)} ({v.Revision})");
            for (int i = 0; i < 10; i++)
            {
                vm.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = (byte)(i + 1) });
                if (i != 2 && i != 9) continue;
                int count = i == 2 ? 5 : 10;
                vm.UpdateChipDisplay(Counter(count));
                test($"{theme} scopes {i + 1}/{count}", !vm.ShowToast && vm.ChipCountText == count.ToString());
            }
            vm.UpdateChipDisplay(new() { ErrorMessage = "read error" });
            test($"{theme} stale count", !vm.ShowToast && vm.ChipCountDetail == "read error");
            var failed = vm.RunAsync(() => throw new InvalidOperationException("open"), area: MainViewModel.Area.Refresh);
            test($"{theme} command recovery", failed.IsCompletedSuccessfully && vm.IsIdle && vm.ToastText == T("ActionFailed") &&
                vm.Logs.Any(entry => entry.Level == LogLevel.Error && entry.Message.Contains(nameof(InvalidOperationException)) && !entry.Message.Contains("open")) &&
                vm.EnrolledFingers.Count == 0 && vm.WindowsHelloCountText == "—");
            bool called = false;
            var empty = vm.RunIdentificationAsync(_ => { called = true; return Task.FromResult(new IdentificationResult()); });
            test($"{theme} no identification without fingerprints", empty.IsCompletedSuccessfully && !called &&
                !vm.IsIdentifying && vm.IdentifyStatusText != T("Touch"));
            vm.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = 2 });
            var error = vm.RunIdentificationAsync(_ => throw new InvalidOperationException("identify"));
            test($"{theme} scan recovery", error.IsCompletedSuccessfully && vm.IsIdle && vm.IdentifyStatusText == T("ScanError"));
            test($"{theme} refresh stays outside the fingerprint list after a scan error", window.Fingers.FingerRefresh.Command == vm.RefreshCommand &&
                window.Fingers.Viewport.Content is System.Windows.Controls.StackPanel list &&
                !list.Children.OfType<System.Windows.Controls.Button>().Any(button => button.Command == vm.RefreshCommand));
            var signal = new TaskCompletionSource<IdentificationResult>();
            CancellationToken token = default;
            vm.SetServiceStatus(AdvApi32Native.SERVICE_STOP_PENDING, T("Stopping"));
            test($"{theme} service stop preserves the list and disables manual refresh",
                !vm.RefreshCommand.CanExecute(null) && vm.EnrolledFingers.Count == 1);
            vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
            var scan = vm.RunIdentificationAsync(ct => { token = ct; return signal.Task; });
            test($"{theme} scan allows commands", vm.RefreshCommand.CanExecute(null) && vm.IsIdentifying);
            window.Close();
            test($"{theme} close requests cancel", token.IsCancellationRequested && vm.IsIdentifying);
            signal.SetResult(new(1, 2));
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            test($"{theme} cancellation", scan.IsCompletedSuccessfully && vm.IsIdle && !vm.IsIdentifying && vm.Highlight == 0);
        }
    }

    private sealed unsafe class PendingIo(uint wait) : SynapticsIoctlService.IDeviceIo
    {
        private byte* _buffer;
        public bool Cancelled { get; private set; }
        public bool Finished { get; private set; }

        public bool Start(IntPtr device, uint code, byte* input, uint inputSize, byte* buffer, uint size, out uint bytes, ref NativeOverlapped request)
        {
            _buffer = buffer;
            bytes = 0;
            Marshal.SetLastPInvokeError(997);
            return false;
        }

        public uint Wait(IntPtr signal, uint timeout)
        {
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            Marshal.SetLastPInvokeError(6);
            return wait;
        }

        public void Cancel(IntPtr device, ref NativeOverlapped request) => Cancelled = true;

        private bool _pending = true;

        public bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool block)
        {
            if (!block && _pending)
            {
                _pending = false;
                bytes = 0;
                Marshal.SetLastPInvokeError(996);
                return false;
            }
            Finished = (wait == 0 ? block : Cancelled && !_pending) &&
                Kernel32Native.WaitForSingleObject(request.EventHandle, 0) == Kernel32Native.WAIT_TIMEOUT;
            bytes = 8;
            _buffer[0] = 42;
            return true;
        }
    }
}
