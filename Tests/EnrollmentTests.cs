using System.Windows;
using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl.Diagnostics;

// The wizard never accesses a real reader in these tests.
internal static class EnrollmentTests
{
    private sealed class Reader(EnrolledFingerItem current) : IEnrollmentService
    {
        public bool StillOccupied;
        public bool RejectDelete, ReaderChanged;
        public int Deletes, Scans, Saves, Failures;
        public readonly List<string> Events = new();
        public void LogEvent(LogLevel level, string message) => Events.Add(message);

        public void CheckFinger(BiometricDeviceInfo device, EnrolledFingerItem item, bool delete)
        {
            if (ReaderChanged) throw new ReaderChangedFailure();
            if (!delete || item != current || RejectDelete) throw new EnrollmentFailure("SlotChanged");
            Deletes++;
        }

        public List<EnrolledFingerItem> EnumCurrentUserEnrollments(BiometricDeviceInfo device) =>
            StillOccupied ? [current] : [];

        public List<EnrolledFingerItem> Enroll(BiometricDeviceInfo device, byte slot, string sid,
            IProgress<EnrollmentProgress> progress, Task approval, CancellationToken token)
        {
            if (slot != current.SubFactor || sid != current.AccountSid) throw new Exception("Wrong target");
            if (Interlocked.Increment(ref Scans) == 1)
            {
                progress.Report(new(1, "LiftCenter", false, 11, 9));
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(4));
                token.ThrowIfCancellationRequested();
                throw new TimeoutException();
            }
            progress.Report(new(2, "BadCapture", false, 80, 3));
            progress.Report(new(3, "CaptureComplete", true, 100));
            approval.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
            Saves++;
            return [current];
        }

        public void LogFailure(Exception error) => Failures++;
    }

    internal static void Run(Action<string, bool> test)
    {
        test("Localized unknown enrollment failure", EnrollmentDialog.FailureText(new Exception("raw")) == T("EnrollmentError"));
        test("Localized duplicate", EnrollmentDialog.FailureText(new WinBioFailure("capture",
            WinBioNative.WINBIO_E_DUPLICATE_TEMPLATE)) == T("DuplicatePrint"));
        var device = new BiometricDeviceInfo { WinBioUnitId = 1 };
        var finger = new EnrolledFingerItem { UnitId = 1, IsCurrentUser = true, AccountSid = WinBioService.CurrentSid, SubFactor = 6 };
        foreach (bool swipe in new[] { false, true })
        foreach (bool replace in new[] { false, true })
        {
            var reader = new Reader(finger);
            var dialog = new EnrollmentDialog(reader, device, "Test", replace ? [finger] : [], 6, swipe);
            test("Choosing a finger reserves the meter space", dialog.Meter.Visibility == Visibility.Hidden &&
                dialog.Primary.Visibility == Visibility.Visible);
            int confirmations = 0;
            if (replace)
            {
                var canceled = dialog.RunPrimaryAsync(_ => false);
                test("Declining leaves the reader untouched", canceled.IsCompletedSuccessfully && !dialog.Started &&
                    reader.Deletes == 0 && reader.Scans == 0);
            }
            var first = dialog.RunPrimaryAsync(item => { confirmations++; return item == finger; });
            if (!replace)
                test("Capture starts without an estimate", dialog.Meter.Visibility == Visibility.Visible &&
                    dialog.Meter.IsIndeterminate && dialog.Meter.Value == 0);
            Wait(() => Volatile.Read(ref reader.Scans) == 1 && dialog.Meter.Value == 11);
            test($"Capture has a separate meter (replace={replace})", dialog.Meter.Visibility == Visibility.Visible &&
                !dialog.Meter.IsIndeterminate && !ButtonProgress.GetIsActive(dialog.Primary) &&
                dialog.Primary.Visibility == Visibility.Collapsed && !dialog.Primary.IsEnabled && dialog.Secondary.IsEnabled);
            test($"Capture guidance swipe={swipe} replace={replace}", dialog.Hint.Text == T(swipe ? "SwipeAgain" : "LiftCenter")
                && dialog.Touches.Text == F(swipe ? "SwipeProgress" : "TouchProgress", 1, 9));
            dialog.Interrupt();
            Wait(() => first.IsCompleted);
            test($"Interrupted scan stays open (replace={replace})", first.IsCompletedSuccessfully && !ButtonProgress.GetIsActive(dialog.Primary) &&
                dialog.Meter.Visibility == Visibility.Hidden && dialog.Meter.Value == 0 && !dialog.Meter.IsIndeterminate &&
                dialog.Primary.Visibility == Visibility.Visible && dialog.Primary.IsEnabled &&
                (string)dialog.Primary.Content == T("Retry") &&
                dialog.Hint.Text == T(replace ? "ReplaceInterrupted" : "RetryHint") && reader.Saves == 0);
            var retry = dialog.RunPrimaryAsync(_ => throw new Exception("Unexpected confirmation"));
            Wait(() => dialog.StageLabel.Text == T("CaptureComplete") || retry.IsCompleted);
            if (retry.IsCompleted) throw new InvalidOperationException($"Unexpected scan result {dialog.Hint.Text} {reader.Scans} {replace}", retry.Exception ?? first.Exception);
            test("Review before saving", dialog.Meter.Visibility == Visibility.Visible && dialog.Meter.Value == 100 &&
                !dialog.Meter.IsIndeterminate && dialog.Primary.Visibility == Visibility.Visible && dialog.Primary.IsEnabled &&
                !ButtonProgress.GetIsActive(dialog.Primary) && reader.Saves == 0 && dialog.Hint.Text == T("ReviewPrintHint"));
            test($"Review samples swipe={swipe} replace={replace}",
                dialog.Touches.Text == F(swipe ? "AcceptedSwipes" : "AcceptedTouches", 3));
            dialog.RunPrimaryAsync(_ => false).GetAwaiter().GetResult();
            test("Save keeps the completed meter and its own loader", ButtonProgress.GetIsActive(dialog.Primary) &&
                !dialog.Primary.IsEnabled && !dialog.Secondary.IsEnabled && dialog.Meter.Value == 100);
            Wait(() => retry.IsCompleted);
            test($"Enrollment journal (replace={replace})", reader.Events.Any(line => line.Contains(T("CaptureAborted")) &&
                line.Contains(F("LogSamples", 1, 0))) && reader.Events.Last().Contains(T(replace ? "ReplaceDone" : "LogAdded")) &&
                reader.Events.Last().Contains(F("LogSamples", 3, 1)) && reader.Events.All(line => !line.Contains(finger.AccountSid)) &&
                reader.Events.Count(line => line.Contains(T("PreviousRemoved"))) == (replace ? 1 : 0));
            test($"Retry scans same slot without deleting again (replace={replace})", retry.IsCompletedSuccessfully && !ButtonProgress.GetIsActive(dialog.Primary) &&
                confirmations == (replace ? 1 : 0) && reader.Deletes == confirmations && reader.Scans == 2 &&
                reader.Saves == 1 && reader.Failures == 0 && dialog.Hint.Text ==
                (replace ? T("ReplaceDone") : F("EnrollmentDone", finger.FingerName)));
            dialog.Close();
        }
        var changed = new Reader(finger) { ReaderChanged = true };
        var replacement = new EnrollmentDialog(changed, device, "Test", [finger], 6);
        var rejected = replacement.RunPrimaryAsync(_ => true);
        Wait(() => rejected.IsCompleted);
        test("Reader change before replacement is distinct from failed deletion",
            rejected.IsCompletedSuccessfully && replacement.Hint.Text == T("ReaderChanged") &&
            changed.Deletes == 0 && changed.Scans == 0);
        replacement.Close();
        foreach (bool stale in new[] { true, false })
        {
            var reader = new Reader(finger) { StillOccupied = true, RejectDelete = stale };
            var dialog = new EnrollmentDialog(reader, device, "Test", [finger], 6);
            var result = dialog.RunPrimaryAsync(_ => true);
            Wait(() => result.IsCompleted);
            test($"No capture on failed deletion check (stale={stale})", result.IsCompletedSuccessfully &&
                reader.Deletes == (stale ? 0 : 1) && reader.Scans == 0 && reader.Failures == 1 &&
                dialog.Hint.Text == T(stale ? "SlotChanged" : "RemovalUnconfirmed") &&
                (string)dialog.Primary.Content == T("Close"));
            dialog.Close();
        }
    }

    private static void Wait(Func<bool> ready)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!ready())
        {
            if (Environment.TickCount64 > deadline) throw new TimeoutException("Enrollment test");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(1);
        }
    }
}
