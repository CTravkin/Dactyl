using System.Diagnostics;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;
using Dactyl.ViewModels;

namespace Dactyl.Diagnostics;

internal static class JournalTests
{
    internal static void Run(Action<string, bool> test)
    {
        foreach (var language in Languages)
        {
            Strings.Apply(language);
            var sample = Journal.Samples(EnrollmentGuide.Create(9, 4, 2, 1, 1, 1));
            test($"{language} journal labels and counts", !new[] { Journal.HelloCount(1), Journal.HelloCount(4),
                F("LogMatches", 1, 2, 3), F("LogSamples", 3, 1), sample }.Any(s => s.Contains('·')) &&
                sample.StartsWith("9 (") && Journal.Samples(EnrollmentGuide.Create(9)) == "9");
            if (language == "ru")
            {
                test("Russian Windows Hello count forms", Journal.HelloCount(0) == "Windows Hello: 0 отпечатков" &&
                    Journal.HelloCount(1) == "Windows Hello: 1 отпечаток" &&
                    Journal.HelloCount(4) == "Windows Hello: 4 отпечатка" &&
                    Journal.HelloCount(5) == "Windows Hello: 5 отпечатков" &&
                    Journal.HelloCount(11) == "Windows Hello: 11 отпечатков" &&
                    Journal.HelloCount(14) == "Windows Hello: 14 отпечатков" &&
                    Journal.HelloCount(21) == "Windows Hello: 21 отпечаток");
                test("Compact sample distribution", sample == "9 (центр 4, верх 2, низ 1, слева 1, справа 1)");
            }
        }
        Strings.Apply("en");
        test("Journal duration in parentheses", Journal.Timed("Test", Stopwatch.GetTimestamp()).EndsWith(" ms)"));
        var vm = new MainViewModel(new AppSettings(), save: _ => { });
        var entry = new LogEntry { Timestamp = new DateTime(2026, 1, 1, 1, 2, 3, 45), Level = LogLevel.Debug, Message = "test" };
        test("Journal milliseconds and severity", entry.Formatted == $"[{entry.Timestamp:HH:mm:ss}.045] [DEBUG] test" &&
            new LogEntry { Level = LogLevel.Error }.LevelTag == "ERROR" && new LogEntry { Level = LogLevel.Hex }.LevelTag == "HEX");

        var reader = new BiometricDeviceInfo
        {
            ModelFamily = "Test", InstanceId = @"USB\VID_047D&PID_8054\secret123",
            DriverInf = @"C:\Users\private\driver.inf", DevicePath = "private-path", DriverVersion = "6.0.20.1123",
            VidPid = "VID_047D&PID_8054", DriverDate = new DateTime(2022, 12, 19)
        };
        vm.ClearLogCommand.Execute(null);
        for (int i = 0; i < 2; i++)
        {
            vm.ObserveReader(reader.InstanceId);
            vm.LogReader(reader);
            vm.ObserveWinBio(true);
            vm.LogChange("count", Journal.HelloCount(4));
        }
        test("Journal suppresses duplicate snapshots", vm.Logs.Count == 4 &&
            vm.Logs[1].Message == "Reader: Test (VID_047D&PID_8054)" &&
            vm.Logs[2].Message == $"Driver: {reader.DriverLabel}");
        vm.LogChange("count", Journal.HelloCount(5));
        vm.ObserveReader(null);
        vm.ObserveReader(null);
        vm.ObserveReader(reader.InstanceId);
        vm.ObserveWinBio(true);
        vm.ObserveWinBio(true);
        test("One disconnect, recovery and count change", vm.Logs.Count == 9 &&
            vm.Logs.Count(e => e.Message == T("LogDisconnected")) == 1 &&
            vm.Logs.Count(e => e.Message == T("LogOffline")) == 1 && vm.Logs.Last().Message == T("LogOnline"));
        int eventCount = vm.Logs.Count;
        vm.ObserveReader("second");
        vm.ObserveWinBio(true);
        test("Switching readers does not simulate an unplug or WinBio recovery", vm.Logs.Count == eventCount);
        vm.ObserveReader(null);
        test("Disconnect after selection is recorded once", vm.Logs.Count == eventCount + 2 &&
            vm.Logs.Last().Message == T("LogOffline"));
        var changed = new ReaderChangedFailure();
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        vm.LogReader(reader);
        eventCount = vm.Logs.Count;
        Strings.Apply("ru");
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        vm.LogReader(reader);
        test("Language does not change the observed reader or service", vm.Logs.Count == eventCount &&
            vm.ServiceText == T("Running") && Journal.Error(changed) == T("ReaderChanged"));
        vm.SetServiceStatus(AdvApi32Native.SERVICE_STOPPED, T("Stopped"));
        test("Service changes remain visible", vm.Logs.Count == eventCount + 1);
        Strings.Apply("en");
        vm.LogSearch(new([], false, null), Stopwatch.GetTimestamp());
        test("Windows Update logs a successful empty search", vm.Logs.Last().Level == LogLevel.Success &&
            vm.Logs.Last().Message.Contains(T("NoOffers")));
        vm.LogSearch(new([new("private", 0, "private", "private 1.2.3.4", null, "private", false)],
            true, unchecked((int)0x80240001)), Stopwatch.GetTimestamp());
        test("Partial search retains HRESULT and version", vm.LogText().Contains("0x80240001") &&
            vm.Logs.Last().Message.Contains("1.2.3.4"));
        vm.ReportDeletion(1, true);
        vm.LogChange("multiline", "first\nsecond");
        var before = vm.LogText();
        string copied = "";
        vm.CopyLog(text => copied = text);
        test("Copy is exact and quiet in the log", copied == before && vm.LogText() == before && vm.ToastText == T("Copied"));
        test("Copy preserves line breaks without separators", copied.EndsWith("first" + Environment.NewLine + "second") &&
            !copied.Contains('·'));
        test("No account, instance, finger name or driver path", !copied.Contains("private") &&
            !copied.Contains("secret123") && !copied.Contains(T("RightThumb")) && !copied.Contains(vm.AccountName));
        test("Sensitive device fields omitted", Journal.Field("secret123", "test", reader) == "—" &&
            Journal.Field("Private", @"PC\private", reader) == "—" && Journal.Field("S-1-5-21-111", "test", reader) == "—");
        vm.CopyLog(_ => throw new Exception(@"C:\Users\private S-1-5-21-111 USB\secret123"));
        test("Failed copy hides exception details", vm.ToastWarning && !vm.LogText().Contains("private") &&
            !vm.LogText().Contains("S-1-") && !vm.LogText().Contains("secret123"));
        vm.ClearLogCommand.Execute(null);
        vm.LogReader(reader);
        test("Clear resets snapshot suppression", vm.Logs.Count == 2 && vm.Logs[1].Message.Contains(reader.DriverVersion));
        vm.EnrolledFingers.Add(new() { UnitId = 1, SubFactor = 1 });
        foreach (int code in new[] { 0, WinBioNative.WINBIO_E_NO_MATCH, WinBioNative.WINBIO_E_BAD_CAPTURE })
        {
            vm.ClearLogCommand.Execute(null);
            var run = vm.RunIdentificationAsync(_ => Task.FromResult(new IdentificationResult(1, 1, code)));
            test($"Recognition summary {code}", run.IsCompletedSuccessfully && vm.Logs.Count == 2 &&
                vm.Logs.Last().Message.Contains(F("LogMatches", code == 0 ? 1 : 0,
                    code == WinBioNative.WINBIO_E_NO_MATCH ? 1 : 0, code == WinBioNative.WINBIO_E_BAD_CAPTURE ? 1 : 0)) &&
                !vm.LogText().Contains(T("RightThumb")));
        }
        vm.SetSensorInfo(new WinBioNative.WINBIO_UNIT_SCHEMA { SensorSubType = 1 });
        bool swipePrompt = false;
        var swipe = vm.RunIdentificationAsync(_ =>
        {
            swipePrompt = vm.IdentifyStatusText == T("SwipeFinger");
            return Task.FromResult(new IdentificationResult(Status: WinBioNative.WINBIO_E_BAD_CAPTURE));
        });
        test("Swipe prompt and rejection use the same gesture", swipe.IsCompletedSuccessfully &&
            swipePrompt && vm.IdentifyStatusText == T("BadSwipe"));
        vm.SetSensorInfo(null);
        foreach (int beforeMiss in new[] { 0, 2, 3, 5 })
        {
            vm.ClearLogCommand.Execute(null);
            int calls = 0;
            bool missed = false;
            var run = vm.RunIdentificationAsync(_ =>
            {
                if (calls == beforeMiss + 1) missed = vm.IdentifyStatusText == T("NoMatch") && vm.Highlight == 0;
                var sample = calls++ == beforeMiss ? new IdentificationResult(Status: WinBioNative.WINBIO_E_UNKNOWN_ID)
                    : new IdentificationResult(1, 1);
                return Task.FromResult(sample);
            }, _ => Task.FromResult(calls < beforeMiss + 2));
            test($"Recognition continues after unknown ID following {beforeMiss} matches",
                run.IsCompletedSuccessfully && calls == beforeMiss + 2 && missed && vm.Highlight == 1 &&
                vm.Logs.Last().Level == LogLevel.Info &&
                vm.Logs.Last().Message.Contains(F("LogMatches", beforeMiss + 1, 1, 0)));
        }
        vm.ClearLogCommand.Execute(null);
        var failed = vm.RunIdentificationAsync(_ =>
            Task.FromResult(new IdentificationResult(Status: WinBioNative.WINBIO_E_INVALID_UNIT)));
        test("Invalid unit still stops recognition", failed.IsCompletedSuccessfully && !vm.IsIdentifying &&
            vm.Highlight == 0 && vm.IdentifyStatusText == T("ScanError") &&
            vm.Logs.Last().Level == LogLevel.Error && vm.Logs.Last().Message.Contains("0x80098002"));
        foreach (int hr in new[] { WinBioNative.WINBIO_E_DEVICE_BUSY, WinBioNative.WINBIO_E_CAPTURE_ABORTED,
                     WinBioNative.WINBIO_E_CANCELED, unchecked((int)0x8009802D) })
        {
            vm.ClearLogCommand.Execute(null);
            int calls = 0;
            var run = vm.RunIdentificationAsync(_ => ++calls switch
            {
                1 => Task.FromResult(new IdentificationResult(Status: hr)),
                2 => throw new WinBioFailure("WinBioOpenSession", hr),
                _ => Task.FromResult(new IdentificationResult(1, 1))
            }, _ => Task.FromResult(calls < 3));
            test($"Recognition resumes after callback and synchronous 0x{hr:X8}",
                run.IsCompletedSuccessfully && calls == 3 && vm.Highlight == 1 &&
                vm.Logs.Count(e => e.Level == LogLevel.Warning && e.Message.Contains($"0x{hr:X8}")) == 2 &&
                vm.Logs.Last().Message.Contains(F("LogMatches", 1, 0, 0)));
        }
        vm.ClearLogCommand.Execute(null);
        int attempts = 0;
        var busy = vm.RunIdentificationAsync(_ =>
        {
            attempts++;
            return Task.FromResult(new IdentificationResult(Status: WinBioNative.WINBIO_E_DEVICE_BUSY));
        }, _ => Task.FromResult(attempts < 10));
        test("Permanent busy stops after three retries", busy.IsCompletedSuccessfully && attempts == 4 &&
            !vm.IsIdentifying && vm.IdentifyStatusText == T("ScanError") && vm.Logs.Last().Level == LogLevel.Error);
        var events = new List<string>();
        WbioServiceController.WithServiceStopped(() => (true, true, ""), () => { events.Add("read"); return true; },
            () => (true, ""), events.Add);
        test("Recorded stop precedes read and restore", events.SequenceEqual(
            new[] { $"WbioSrvc: {T("Stopped")}", "read", T("LogServiceRestored") }));
        events.Clear();
        WbioServiceController.WithServiceStopped(() => (true, false, ""), () => true, () => (true, ""), events.Add);
        test("No invented service transition", events.Count == 0);
        vm.ClearLogCommand.Execute(null);
        for (int i = 0; i < MainViewModel.MaxEntries + 200; i++) vm.LogChange("stress", $"Event {i}");
        test("Bounded journal preserves recent records and discloses truncation",
            vm.Logs.Count == MainViewModel.MaxEntries && vm.Logs[0].Message == T("LogTruncated") &&
            vm.Logs[1].Message == "Event 201" && vm.Logs.Last().Message == $"Event {MainViewModel.MaxEntries + 199}" &&
            vm.LogText().Contains(T("LogTruncated")));
        vm.ClearLogCommand.Execute(null);
        vm.LogChange("stress", "after clear");
        test("Clear also resets log truncation", vm.Logs.Count == 1 && vm.Logs[0].Message == "after clear");
    }
}
