using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class LifecycleTests
{
    internal static void Run(Action<string, bool> test)
    {
        TestRecognition(test);
        TestServiceTransition(test);
        TestMaintenance(test);
        TestNativeReplies(test);
        TestSettings(test);
    }

    private static void PumpUntil(Func<bool> ready)
    {
        long end = Environment.TickCount64 + 5000;
        while (!ready())
        {
            if (Environment.TickCount64 >= end) throw new TimeoutException("Lifecycle test");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(1);
        }
    }

    private static void TestRecognition(Action<string, bool> test)
    {
        var vm = new MainViewModel(new AppSettings(), save: _ => { });
        vm.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = 2 });
        var first = new TaskCompletionSource<IdentificationResult>();
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        int callbackThread = 0;
        int dispatcherThread = Environment.CurrentManagedThreadId;
        CancellationTokenRegistration registration = default;
        var scan = vm.RunIdentificationAsync(token =>
        {
            registration = token.Register(() =>
            {
                callbackThread = Environment.CurrentManagedThreadId;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(3));
            });
            return first.Task;
        });
        vm.SetFocused(false);
        bool deferred = entered.Wait(TimeSpan.FromSeconds(2)) && callbackThread != dispatcherThread;
        release.Set();
        registration.Dispose();
        first.SetResult(new(1, 2));
        PumpUntil(() => scan.IsCompleted);
        test("Cancellation runs off the dispatcher, late match discarded",
            deferred && scan.IsCompletedSuccessfully && !vm.IsIdentifying && vm.Highlight == 0);

        int calls = 0;
        vm.ClearLogCommand.Execute(null);
        var sequence = vm.RunIdentificationAsync(_ =>
        {
            calls++;
            return Task.FromResult((calls % 4) switch
            {
                1 => new IdentificationResult(Status: WinBioNative.WINBIO_E_SESSION_BUSY),
                2 => new IdentificationResult(Status: WinBioNative.WINBIO_E_DEVICE_BUSY),
                3 => new IdentificationResult(Status: WinBioNative.WINBIO_E_CAPTURE_ABORTED),
                _ => new IdentificationResult(Status: WinBioNative.WINBIO_E_NO_MATCH)
            });
        }, _ => Task.FromResult(calls < 12));
        test("A normal miss resets the retry budget", sequence.IsCompletedSuccessfully && calls == 12 &&
            vm.Logs.Last().Message.Contains(F("LogMatches", 0, 3, 0)));
        calls = 0;
        bool busyShown = false;
        var contention = vm.RunIdentificationAsync(_ =>
        {
            if (++calls == 1) throw new MaintenanceBusyFailure();
            return Task.FromResult(new IdentificationResult(Status: WinBioNative.WINBIO_E_NO_MATCH));
        }, _ =>
        {
            if (calls == 1) busyShown = vm.IdentifyStatusText == T("MaintenanceBusy");
            return Task.FromResult(calls == 1);
        });
        test("Capture resumes after maintenance without reporting a sensor fault",
            contention.IsCompletedSuccessfully && busyShown && calls == 2 && vm.Logs.Last().Level == LogLevel.Info);
        calls = 0;
        var delayed = new TaskCompletionSource<bool>();
        var retry = vm.RunIdentificationAsync(_ =>
        {
            calls++;
            return Task.FromResult(new IdentificationResult(Status: WinBioNative.WINBIO_E_DEVICE_BUSY));
        }, _ => delayed.Task);
        vm.SetFocused(false);
        delayed.SetResult(true);
        PumpUntil(() => retry.IsCompleted);
        test("Late backoff completion does not rearm a canceled request",
            retry.IsCompletedSuccessfully && calls == 1 && !vm.IsIdentifying && vm.Logs.Last().Level == LogLevel.Info);

        foreach (int status in new[] { WinBioNative.E_ACCESSDENIED, WinBioNative.WINBIO_E_DISABLED,
                     WinBioNative.WINBIO_E_DATABASE_CORRUPTED, WinBioNative.WINBIO_E_INVALID_UNIT })
        {
            calls = 0;
            var terminal = vm.RunIdentificationAsync(_ =>
            {
                calls++;
                throw new WinBioFailure("WinBioOpenSession", status);
            }, _ => Task.FromResult(calls < 10));
            test($"No automatic retry for 0x{status:X8}", terminal.IsCompletedSuccessfully && calls == 1 &&
                vm.Logs.Last().Level == LogLevel.Error && vm.Logs.Last().Message.Contains($"0x{status:X8}"));
        }
    }

    private static void TestServiceTransition(Action<string, bool> test)
    {
        var vm = new MainViewModel(new AppSettings { HomePage = "Fingers" }, save: _ => { });
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        vm.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = 2 });
        CancellationToken active = default;
        var pending = new TaskCompletionSource<IdentificationResult>();
        var watch = vm.RunIdentificationAsync(token => { active = token; return pending.Task; });
        vm.SetServiceStatus(AdvApi32Native.SERVICE_STOP_PENDING, T("Stopping"));
        test("Pending service stop cancels capture before SCM completion", active.IsCancellationRequested &&
            vm.IdentifyStatusText == T("Paused") && vm.IsIdentifying);
        pending.SetResult(new(1, 2));
        PumpUntil(() => watch.IsCompleted);
        test("Drained capture cannot overwrite service pause", watch.IsCompletedSuccessfully &&
            !vm.IsIdentifying && vm.Highlight == 0 && vm.IdentifyStatusText == T("Paused"));
        var locate = new TaskCompletionSource<bool>();
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        active = default;
        var touch = vm.RunTouchTestAsync(token => { active = token; return locate.Task; });
        vm.SetServiceStatus(AdvApi32Native.SERVICE_STOP_PENDING, T("Stopping"));
        bool canceled = active.IsCancellationRequested;
        locate.SetResult(true);
        PumpUntil(() => touch.IsCompleted);
        test("Service stop drains locate and discards a late touch", canceled && touch.IsCompletedSuccessfully &&
            vm.TouchHint == T("TestHint") && vm.IsIdle);
        var reader = new BiometricDeviceInfo { WinBioUnitId = 1 };
        void State(uint state)
        {
            vm.SetServiceStatus(state, AdvApi32Native.StateLabel(state));
            vm.IsResetPage = true;
            vm.PublishFeatures(new(reader, false, true, true, false, false, true, [], false, null, null));
        }
        State(AdvApi32Native.SERVICE_STOP_PENDING);
        State(AdvApi32Native.SERVICE_STOP_PENDING);
        bool disabled = !vm.TouchCommand.CanExecute(null);
        int attempts = 0;
        Task<bool> Detect(CancellationToken _) { attempts++; return Task.FromResult(true); }
        var repeated = vm.RunTouchTestAsync(Detect);
        test("No second locate while SCM remains stop pending", disabled && attempts == 0 &&
            repeated.IsCompletedSuccessfully && vm.IsIdle);
        foreach (uint state in new[] { AdvApi32Native.SERVICE_STOPPED, AdvApi32Native.SERVICE_RUNNING })
        {
            State(state);
            attempts = 0;
            test($"Explicit locate available in service state {state}", vm.TouchCommand.CanExecute(null) &&
                vm.RunTouchTestAsync(Detect).IsCompletedSuccessfully && attempts == 1 && vm.TouchHint == T("TouchDetected"));
        }
        State(AdvApi32Native.SERVICE_RUNNING);
        var busy = vm.RunTouchTestAsync(_ => throw new MaintenanceBusyFailure());
        test("A contended touch test reports busy instead of a faulty sensor",
            busy.IsCompletedSuccessfully && vm.TouchHint == T("MaintenanceBusy") && vm.IsIdle);
        test("Probe distinguishes no readers from missing service status",
            SelfTestRunner.ProbeResult([], (true, AdvApi32Native.SERVICE_STOPPED, T("Stopped"))).ok &&
            !SelfTestRunner.ProbeResult([], (false, 0, "OpenService (5)")).ok);
    }

    private static void TestMaintenance(Action<string, bool> test)
    {
        string gate = $"Local\\Dactyl.Test.{Guid.NewGuid():N}";
        bool blocked = WbioServiceController.Exclusive(() => Task.Run(() =>
        {
            try { return WbioServiceController.Exclusive(() => false, gate); }
            catch (InvalidOperationException error) { return error.Message == T("MaintenanceBusy"); }
        }).GetAwaiter().GetResult(), gate);
        test("Concurrent maintenance cannot overlap a service transition",
            blocked && WbioServiceController.Exclusive(() => true, gate));

        var bio = new WinBioService((_, _) => { }, gate);
        // A missing unit fails validation before touching WinBio if the guard is missing.
        var unbound = new BiometricDeviceInfo();
        static bool BusyOnOtherThread(Action operation) => Task.Run(() =>
        {
            try { operation(); return false; }
            catch (MaintenanceBusyFailure) { return true; }
            catch (EnrollmentFailure) { return false; }
        }).GetAwaiter().GetResult();
        test("Maintenance excludes identification before unit lookup", WbioServiceController.Exclusive(
            () => BusyOnOtherThread(() => bio.IdentifyFinger(unbound, [], default)), gate));
        test("Maintenance excludes touch detection before unit lookup", WbioServiceController.Exclusive(
            () => BusyOnOtherThread(() => bio.DetectTouch(unbound, default)), gate));
        bool blockedDuringClose = false;
        using var canceled = new CancellationTokenSource();
        try
        {
            bio.Capture<bool>(canceled.Token, () =>
            {
                try { canceled.Cancel(); throw new OperationCanceledException(canceled.Token); }
                finally
                {
                    blockedDuringClose = BusyOnOtherThread(() => WbioServiceController.Exclusive(() => true, gate));
                }
            });
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
        test("Cancellation excludes maintenance until capture cleanup completes",
            blockedDuringClose && WbioServiceController.Exclusive(() => true, gate));

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var window = new MainWindow(new AppSettings(), _ => { });
        var restartModel = (MainViewModel)window.DataContext;
        int closed = 0;
        window.Closed += (_, _) => closed++;
        var restart = restartModel.RunAsync(() => SensorDevice.RunRestartAsync(_ =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(4));
            return 0;
        }, TimeSpan.FromMilliseconds(400), () => restartModel.Feedback(MainViewModel.Area.Sensor, "SensorTimeout", true),
            gate), MainViewModel.Area.Sensor);
        PumpUntil(() => entered.IsSet && restartModel.Logs.Any(l => l.Message.Contains(T("SensorTimeout"))));
        window.Close();
        test("Close deferred after PnP timeout while child still runs", closed == 0 && restartModel.IsBusy && !restart.IsCompleted);
        bool held = false;
        try { WbioServiceController.Exclusive(() => true, gate); }
        catch (InvalidOperationException e) { held = e.Message == T("MaintenanceBusy"); }
        finally { release.Set(); }
        test("PnP timeout keeps maintenance locked until worker exit", held);
        PumpUntil(() => restart.IsCompleted && closed == 1);
        test("Deferred close completes once after PnP exit", restart.IsCompletedSuccessfully && restartModel.IsIdle && closed == 1);
        test("Maintenance is available immediately after deferred close",
            WbioServiceController.Exclusive(() => true, gate));
        using var lateExit = new ManualResetEventSlim();
        int warnings = 0;
        var late = SensorDevice.RunRestartAsync(_ =>
        {
            lateExit.Wait(TimeSpan.FromSeconds(4));
            return 3010;
        }, TimeSpan.FromMilliseconds(400), () => { warnings++; lateExit.Set(); }, gate);
        PumpUntil(() => late.IsCompleted);
        test("PnP late reboot requirement is preserved after warning", warnings == 1 &&
            late.IsCompletedSuccessfully && SensorDevice.RestartError(late.Result) == "SensorReboot");
        bool launched = false;
        var preflight = SensorDevice.RunRestartAsync(token =>
        {
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(4));
            token.ThrowIfCancellationRequested();
            launched = true;
            return 0;
        }, TimeSpan.FromMilliseconds(400), () => { }, gate);
        PumpUntil(() => preflight.IsCompleted);
        test("PnP timeout before launch does not run a stale command", !launched &&
            preflight.Exception?.GetBaseException() is TimeoutException);
        bool before = false;
        try { SynapticsIoctlService.ExecuteMaintenance<int>(_ => throw new IOException(), _ => 0); }
        catch (IOException) { before = true; }
        test("No delivery claim on failed open", before);
        foreach (bool timeout in new[] { true, false })
        {
            int sent = 0;
            MaintenanceFailure? failure = null;
            try
            {
                SynapticsIoctlService.ExecuteMaintenance<bool>(command =>
                    WbioServiceController.WithServiceStopped(() => (true, true, ""),
                        () => command(IntPtr.Zero), () => (false, "Win32 5")), _ =>
                    {
                        sent++;
                        if (timeout) throw new TimeoutException("Win32 1460");
                        return true;
                    });
            }
            catch (MaintenanceFailure error) { failure = error; }
            test($"Failed restoration preserves uncertain delivery (timeout={timeout})", sent == 1 &&
                failure != null && failure.Message.Contains(T("RestoreFailed")) &&
                (!timeout || failure.Message.Contains("1460")));
            foreach (var area in new[] { MainViewModel.Area.Erase, MainViewModel.Area.ResetOwner })
            {
                var vm = new MainViewModel(new AppSettings(), save: _ => { });
                var run = vm.RunAsync(() => throw failure!, area);
                test($"{area} warns about BOTH uncertain command and restore failure ({timeout})",
                    run.IsCompletedSuccessfully && vm.ToastWarning && vm.ToastText.Contains(T("RestoreFailed")) &&
                    vm.ToastText.Contains(T(area == MainViewModel.Area.Erase ? "EraseUnknown" : "ResetUnknown")) &&
                    vm.Logs.All(entry => entry.Level != LogLevel.Success));
            }
        }
        var pending = new MainViewModel(new AppSettings(), save: _ => { });
        pending.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = 2 });
        pending.SetReading(new("1.0", true, false));
        bool refreshed = false;
        pending.SetDriverPending(true);
        pending.ShowUnconfirmedDriver(new MaintenanceFailure(new IOException()));
        test("A lost driver result clears stale data and warns without claiming failure",
            pending.EnrolledFingers.Count == 0 && !pending.HasWbdi && pending.DriverStatus == T("InstallUnconfirmed"));
        var blockedRefresh = pending.RunAsync(() => { refreshed = true; return Task.CompletedTask; },
            MainViewModel.Area.Refresh);
        test("Refresh is deferred while a detached driver worker still runs",
            blockedRefresh.IsCompletedSuccessfully && !refreshed && !pending.RefreshCommand.CanExecute(null) &&
            !pending.IsBusy && !pending.IsIdle);
        pending.SetDriverPending(false);
        var resumed = pending.RunAsync(() => { refreshed = true; return Task.CompletedTask; },
            MainViewModel.Area.Refresh);
        test("A detached driver's exit re-enables refresh", pending.IsIdle && resumed.IsCompletedSuccessfully && refreshed);
        var detachedWindow = new MainWindow(new AppSettings(), _ => { });
        var detached = (MainViewModel)detachedWindow.DataContext;
        bool closedWhilePending = false;
        detachedWindow.Closed += (_, _) => closedWhilePending = true;
        detached.SetDriverPending(true);
        detachedWindow.Close();
        test("A detached worker cannot trap the window on close", closedWhilePending);
        var busy = new MainViewModel(new AppSettings(), save: _ => { });
        var blockedRestart = busy.RunAsync(() => throw new MaintenanceBusyFailure(), MainViewModel.Area.Service);
        test("Maintenance contention replaces the service progress notice", blockedRestart.IsCompletedSuccessfully &&
            busy.ServiceError && busy.ServiceText == T("MaintenanceBusy"));
        foreach (var action in new[] { MainViewModel.Area.Sensor, MainViewModel.Area.Read, MainViewModel.Area.Indicator })
        {
            var snapshot = new MainViewModel(new AppSettings(), save: _ => { });
            snapshot.EnrolledFingers.Add(new() { UnitId = 2, SubFactor = 1 });
            snapshot.SetReading(new("1.0", true, true));
            var refused = snapshot.RunAsync(() => throw new MaintenanceBusyFailure(), action);
            test($"Refused {action} preserves the snapshot", refused.IsCompletedSuccessfully &&
                snapshot.EnrolledFingers.Count == 1 && snapshot.IndicatorKnown && snapshot.IndicatorEnabled &&
                snapshot.WbdiVersion == "1.0" && snapshot.ToastText == T("MaintenanceBusy"));
        }
        foreach (string key in new[] { "OwnerUnconfirmed", "EraseUnconfirmed" })
        foreach (string? secondary in new string?[] { null, "Disconnected", "RefreshError" })
        {
            var vm = new MainViewModel(new AppSettings(), save: _ => { });
            vm.Toast("SaveError");
            var task = vm.ReportMaintenanceAsync(() => T(key), () =>
            {
                if (secondary != null) vm.Toast(secondary);
                return Task.CompletedTask;
            });
            test($"Command outcome survives refresh {key} {secondary}", task.IsCompletedSuccessfully &&
                vm.ToastWarning && vm.ToastText == T(key) + (secondary == null ? "" : Environment.NewLine + T(secondary)));
        }
        var device = new BiometricDeviceInfo { DisplayName = "Reader", SelectionLabel = "2. Reader (test)" };
        foreach (var mode in new[] { "IndicatorOn", "IndicatorOff" })
        {
            var dialog = ConfirmationDialog.MaintenanceDialog(device, mode);
            test($"Indicator confirmation {mode}", dialog.Title.Contains(T(mode)) && dialog.Reader.Text == device.SelectionLabel &&
                dialog.Prompt.Text == T("IndicatorTip") && dialog.Decline.IsDefault && dialog.Decline.IsCancel);
            dialog.Close();
        }
        var target = new EnrolledFingerItem { UnitId = 3, AccountSid = "test", SubFactor = 5, IsCurrentUser = true };
        var other = new EnrolledFingerItem { UnitId = 3, AccountSid = "test", SubFactor = 6, IsCurrentUser = true };
        var deletion = ConfirmationDialog.DeleteDialog(target, "test", device: device);
        test("Deletion identifies the selected reader", deletion.ReaderLine.Visibility == Visibility.Visible &&
            deletion.Reader.Text == device.SelectionLabel);
        deletion.Close();
        test("An unexpected empty list cannot confirm deleting only one of two slots",
            !WinBioService.RemovalVerified([target, other], [], target) &&
            WinBioService.RemovalVerified([target, other], [other], target) &&
            WinBioService.RemovalVerified([target], [], target));
        test("Restart requires previously available WinBio unit",
            !MainViewModel.RestartVerified("Running", true, null, false, false) &&
            !MainViewModel.RestartVerified("Running", true, 7, true, false) &&
            !MainViewModel.RestartVerified("NotReady", true, 7, true, true) &&
            MainViewModel.RestartVerified("Running", true, 7, true, true) &&
            MainViewModel.RestartVerified("Running", false, null, false, false));
    }

    private static void TestNativeReplies(Action<string, bool> test)
    {
        static bool Reject(IntPtr ptr, long count)
        {
            try { WinBioService.ArrayCount(ptr, new IntPtr(count), 256); return false; }
            catch (InvalidDataException) { return true; }
        }
        test("WinBio rejects impossible counts and null arrays", Reject(IntPtr.Zero, 1) &&
            Reject(new(1), -1) && Reject(new(1), 257) && WinBioService.ArrayCount(IntPtr.Zero, IntPtr.Zero, 256) == 0);
        IntPtr buffer = Marshal.AllocHGlobal(17);
        try
        {
            Marshal.WriteInt32(buffer, 8, 84);
            Marshal.WriteInt32(buffer, 12, 8);
            Marshal.WriteByte(buffer, 16, 5);
            Marshal.WriteInt32(buffer, unchecked((int)0x8009802C));
            test("Stale template progress ignored", WinBioService.ReadProgress(buffer, 17, 5) == null);
            Marshal.WriteInt32(buffer, WinBioNative.WINBIO_I_MORE_DATA);
            test("Use progress only for a matching, complete header", WinBioService.ReadProgress(buffer, 17, 5) == 84 &&
                WinBioService.ReadProgress(buffer, 16, 5) == null && WinBioService.ReadProgress(buffer, 17, 4) == null);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void TestSettings(Action<string, bool> test)
    {
        string dir = Directory.CreateTempSubdirectory("Dactyl-").FullName;
        string path = Path.Combine(dir, "settings.json");
        try
        {
            ThemeService.SaveSettings(new() { Theme = AppThemeMode.Light, HomePage = "Log" }, path);
            bool blocked = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { ThemeService.SaveSettings(new() { HomePage = "Fingers" }, path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { blocked = true; }
            }
            test("Locked preferences survive failed replacement without staging residue", blocked &&
                ThemeService.LoadSettings(path) is { Theme: AppThemeMode.Light, HomePage: "Log" } &&
                Directory.GetFiles(dir).Length == 1);
            ThemeService.SaveSettings(new() { Language = "pt", HomePage = "Reset", ShowHands = true }, path);
            test("Replace and reload preferences", ThemeService.LoadSettings(path) is
                { Language: "pt", Theme: AppThemeMode.System, HomePage: "Reset", ShowHands: true });
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
