using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl;

public partial class EnrollmentDialog : Window
{
    private enum Stage { Choosing, Removing, Capturing, Interrupted, Review, Saving, Done, Failed }
    private sealed record FingerOption(byte Slot, string Group, string Label, string Content, bool Taken)
    {
        public string AccessibleName => Taken ? $"{Content}, {T("Taken")}" : Content;
        public override string ToString() => AccessibleName;
    }
    private readonly IEnrollmentService _service;
    private readonly BiometricDeviceInfo _device;
    private readonly string _sid = WinBioService.CurrentSid;
    private IReadOnlyList<EnrolledFingerItem> _items;
    private Stage _stage;
    private TaskCompletionSource? _approval;
    private CancellationTokenSource? _capture;
    private EnrolledFingerItem? _replacement;
    private bool _removed;
    private bool _lostFocus;
    private byte _slot;
    internal bool Started { get; private set; }

    private readonly bool _swipe;

    internal EnrollmentDialog(IEnrollmentService service, BiometricDeviceInfo device, string account,
        IReadOnlyList<EnrolledFingerItem> items, byte choice, bool swipe = false)
    {
        InitializeComponent();
        _swipe = swipe;
        _service = service;
        _device = device;
        _items = items;
        Account.Content = account;
        Hands.Chosen += slot => Picker.SelectedValue = Picker.SelectedValue is byte current && current == slot ? (byte)0 : slot;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this, ThemeService.IsLight);
        Closing += (_, e) =>
        {
            if (_stage == Stage.Removing) { e.Cancel = true; return; }
            if (_capture == null) return;
            e.Cancel = true;
            if (_stage != Stage.Saving) _ = WinBioService.CancelScanAsync(_capture, _service.LogFailure);
        };
        Deactivated += (_, _) => Interrupt();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Picker.IsDropDownOpen) Close();
        };
        Choose(choice);
    }

    internal void Interrupt()
    {
        if (_stage is not (Stage.Capturing or Stage.Removing)) return;
        _lostFocus = true;
        if (_capture != null) _ = WinBioService.CancelScanAsync(_capture, _service.LogFailure);
    }

    private void ShowStage(Stage stage, string hint, int? accepted = null, int? expected = null, int? percent = null)
    {
        _stage = stage;
        bool replacing = stage == Stage.Choosing && _replacement != null;
        StageLabel.Text = T(stage switch
        {
            Stage.Choosing => replacing ? "ReplaceTitle" : "PickFinger",
            Stage.Removing => "Removing",
            Stage.Capturing => "ScanningPrint",
            Stage.Interrupted => "CaptureAborted",
            Stage.Review => "CaptureComplete",
            Stage.Saving => "SavingPrint",
            Stage.Done => "EnrollmentFinished",
            _ => "Error"
        });
        var tone = stage switch
        {
            Stage.Done => "Success",
            Stage.Failed => "Danger",
            Stage.Removing or Stage.Interrupted => "Warning",
            _ => replacing ? "Warning" : null
        };
        StageBadge.SetResourceReference(Border.BackgroundProperty, tone == null ? "SurfaceAltBrush" : tone + "BgBrush");
        StageLabel.SetResourceReference(TextBlock.ForegroundProperty, tone == null ? "TextPrimaryBrush" : tone + "TextBrush");
        Hint.Text = hint;
        Touches.Visibility = accepted.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Touches.Text = accepted.HasValue
            ? expected.HasValue ? F(_swipe ? "SwipeProgress" : "TouchProgress", accepted.Value, expected.Value)
                : F(_swipe ? "AcceptedSwipes" : "AcceptedTouches", accepted.Value)
            : string.Empty;
        Hands.IsEnabled = Picker.IsEnabled = stage == Stage.Choosing;
        bool scanning = stage == Stage.Capturing;
        bool captured = stage is Stage.Review or Stage.Saving or Stage.Done;
        Meter.Visibility = scanning || captured ? Visibility.Visible : Visibility.Hidden;
        Meter.IsIndeterminate = scanning && percent == null;
        Meter.Value = captured ? Meter.Maximum : percent ?? 0;

        bool working = stage is Stage.Removing or Stage.Saving;
        ButtonProgress.SetIsActive(Primary, working);
        Primary.Visibility = scanning ? Visibility.Collapsed : Visibility.Visible;
        Primary.IsEnabled = !scanning && !working;
        Secondary.IsEnabled = !working;
        Primary.Content = T(stage switch
        {
            Stage.Choosing => replacing ? "Replace" : "BeginCapture",
            Stage.Removing => "Replace",
            Stage.Interrupted => "Retry",
            Stage.Review or Stage.Saving => "SavePrint",
            Stage.Failed => "Close",
            _ => "Done"
        });
        Secondary.Content = T(stage == Stage.Done ? "AddAnother" : "Cancel");
        Secondary.Visibility = stage == Stage.Failed || (stage == Stage.Done &&
            !Enumerable.Range(0, 11).Any(i => WinBioService.ChooseSlot(_items, (byte)i) != 0))
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PopulatePicker(byte choice)
    {
        Hands.Populate(_items, true);
        Hands.Select(choice);
        var options = new List<FingerOption> { new(0, "", T("NoFinger"), T("NoFinger"), false) };
        string[] names = ["Thumb", "IndexFinger", "MiddleFinger", "RingFinger", "LittleFinger"];
        for (byte slot = 1; slot <= 10; slot++)
        {
            bool taken = _items.Any(item => item.SubFactor == slot);
            var label = T(names[(slot - 1) % 5]);
            options.Add(new(slot, T(slot <= 5 ? "RightHand" : "LeftHand"), label,
                WinBioNative.GetSubFactorName(slot), taken));
        }
        var view = new ListCollectionView(options);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FingerOption.Group)));
        Picker.SelectedValuePath = nameof(FingerOption.Slot);
        Picker.ItemsSource = view;
        Picker.SelectedValue = choice;
    }

    private void Choose(byte choice)
    {
        _removed = false;
        _replacement = null;
        ShowStage(Stage.Choosing, "");
        PopulatePicker(choice <= 10 ? choice : (byte)0);
        UpdateChoice();
    }

    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_stage == Stage.Choosing) UpdateChoice();
    }

    private void UpdateChoice()
    {
        if (Picker.SelectedItem is not FingerOption option) return;
        byte choice = option.Slot;
        Hands.Select(choice);
        _replacement = option.Taken && _items.Count(i => i.SubFactor == choice) == 1 &&
            WinBioService.HasSlot(_items, _device.WinBioUnitId ?? 0, choice, _sid)
            ? _items.First(i => i.SubFactor == choice) : null;
        _slot = _replacement != null ? choice : WinBioService.ChooseSlot(_items, choice);
        Picker.ToolTip = choice == 0 ? null : T("DeselectHint");
        ShowStage(Stage.Choosing, _replacement != null ? T("ReplaceHint") :
            _slot == 0 ? T(choice == 0 ? "NoNumbers" : "SlotChanged") :
            F(choice == 0 ? "ChoosePrintHint" : "StartPrintHint", T("BeginCapture")));
        Primary.IsEnabled = _slot != 0;
    }

    private void OnSecondary(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) Choose(0);
        else Close();
    }

    private bool ConfirmReplacement(EnrolledFingerItem target)
    {
        var confirm = ConfirmationDialog.DeleteDialog(target, (string)Account.Content, replace: true, device: _device);
        confirm.Owner = this;
        return confirm.ShowDialog() == true;
    }

    private async void OnPrimary(object sender, RoutedEventArgs e) => await RunPrimaryAsync(ConfirmReplacement);

    internal async Task RunPrimaryAsync(Func<EnrolledFingerItem, bool> confirm)
    {
        if (_stage is Stage.Done or Stage.Failed) { Close(); return; }
        if (_stage == Stage.Review)
        {
            ShowStage(Stage.Saving, T("WaitPrintHint"));
            _approval!.SetResult();
            return;
        }
        if (_stage is not (Stage.Choosing or Stage.Interrupted) || _slot == 0) return;
        _lostFocus = false;
        if (_stage == Stage.Choosing && _replacement is { } target)
        {
            if (!confirm(target)) return;
            if (!await RemovePrevious(target)) return;
            if (_lostFocus) { ShowInterruption(); return; }
        }
        await Scan();
    }

    private async Task<bool> RemovePrevious(EnrolledFingerItem target)
    {
        Started = true;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _service.LogEvent(LogLevel.Info, T("DeleteToReplace"));
        ShowStage(Stage.Removing, T("RemovingHint"));
        bool sent = false;
        try
        {
            if (_slot is < 1 or > 10 || target.SubFactor != _slot || target.AccountSid != _sid ||
                target.UnitId != _device.WinBioUnitId || !_items.Contains(target) || !target.IsCurrentUser)
                throw new EnrollmentFailure("SlotChanged");
            await Task.Run(() => _service.CheckFinger(_device, target, delete: true));
            sent = true;
            var remaining = await Task.Run(() => _service.EnumCurrentUserEnrollments(_device));
            if (!WinBioService.RemovalVerified(_items, remaining, target))
                throw new EnrollmentFailure("RemovalUnconfirmed");
            _items = remaining;
            _replacement = null;
            _removed = true;
            _service.LogEvent(LogLevel.Success, Journal.Timed(T("PreviousRemoved"), start));
            PopulatePicker(_slot);
            return true;
        }
        catch (Exception ex)
        {
            _service.LogFailure(ex);
            _service.LogEvent(LogLevel.Error, Journal.Timed(T(sent ? "RemovalUnconfirmed" : "RemovalFailed"), start));
            ShowStage(Stage.Failed, sent ? T("RemovalUnconfirmed") :
                ex is ReaderChangedFailure ? T("ReaderChanged") :
                ex is MaintenanceBusyFailure ? T("MaintenanceBusy") :
                ex is EnrollmentFailure failure ? failure.Message : T("RemovalFailed"));
            return false;
        }
    }

    private void ShowInterruption() =>
        ShowStage(Stage.Interrupted, T(_removed ? "ReplaceInterrupted" : "RetryHint"));

    // Count reports on the capture thread even if the UI has already canceled pending progress callbacks.
    private sealed class CaptureStats(bool swipe, IProgress<EnrollmentProgress> ui) : IProgress<EnrollmentProgress>
    {
        private int _accepted, _rejected;
        private int? _expected;

        public void Report(EnrollmentProgress step)
        {
            _expected ??= step.Expected;
            _accepted = step.Accepted;
            if (step.Hint == "BadCapture") _rejected++;
            ui.Report(step);
        }

        public string Summary => F("LogSamples", _accepted, _rejected) +
            (_expected is int n ? $" ({T(swipe ? "SwipeCount" : "SampleCount")}: {n})" : "");
    }

    private async Task Scan()
    {
        Started = true;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _service.LogEvent(LogLevel.Info, T(_removed ? "ReplaceTitle" : "EnrollmentTitle"));
        string result = "OperationCanceled";
        var level = LogLevel.Info;
        ShowStage(Stage.Capturing, T(_swipe ? "SwipeFinger" : "Touch"));
        Secondary.Focus();
        using var capture = new CancellationTokenSource();
        _capture = capture;
        var approval = _approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new CaptureStats(_swipe, new Progress<EnrollmentProgress>(step =>
        {
            if (_capture != capture || capture.IsCancellationRequested || _stage != Stage.Capturing) return;
            ShowProgress(step);
        }));
        try
        {
            _items = await Task.Run(() => _service.Enroll(_device, _slot, _sid, progress, approval.Task, capture.Token), capture.Token);
            level = LogLevel.Success;
            result = _removed ? "ReplaceDone" : "LogAdded";
            ShowResult();
        }
        catch (OperationCanceledException) when (capture.IsCancellationRequested) { }
        catch (WinBioFailure ex) when (capture.IsCancellationRequested) { _service.LogFailure(ex); }
        catch (WinBioFailure ex) when (_stage == Stage.Capturing &&
            ex.Status is WinBioNative.WINBIO_E_CAPTURE_ABORTED or WinBioNative.WINBIO_E_CANCELED)
        {
            _service.LogFailure(ex);
            result = "CaptureAborted";
            level = LogLevel.Warning;
            ShowInterruption();
        }
        catch (Exception ex)
        {
            _service.LogFailure(ex);
            level = LogLevel.Error;
            result = ex is EnrollmentFailure { Key: "EnrollmentUnconfirmed" } ? "EnrollmentUnconfirmed" : "EnrollmentError";
            var message = FailureText(ex);
            if (_removed && ex is not EnrollmentFailure { Key: "EnrollmentUnconfirmed" })
                message = T("PreviousRemoved") + "\n" + message;
            ShowStage(Stage.Failed, message);
        }
        finally
        {
            if (result == "OperationCanceled" && _lostFocus) result = "CaptureAborted";
            _service.LogEvent(level, Journal.Timed($"{T(result)}: {progress.Summary}", start));
            _capture = null;
            _approval = null;
            if (capture.IsCancellationRequested)
            {
                if (_lostFocus) ShowInterruption();
                else if (_removed) ShowStage(Stage.Failed, T("ReplaceCanceled"));
                else Close();
            }
        }
    }

    internal static string FailureText(Exception ex) => ex switch
    {
        MaintenanceBusyFailure => T("MaintenanceBusy"),
        ReaderChangedFailure => T("ReaderChanged"),
        EnrollmentFailure known => known.Message,
        WinBioFailure native => T(native.Status switch
        {
            WinBioNative.WINBIO_E_DUPLICATE_TEMPLATE => "DuplicatePrint",
            WinBioNative.WINBIO_E_DUPLICATE_ENROLLMENT => "SlotChanged",
            WinBioNative.WINBIO_E_DATABASE_FULL => "StorageFull",
            WinBioNative.WINBIO_E_DEVICE_BUSY => "Busy",
            WinBioNative.WINBIO_E_INVALID_UNIT => "ReaderChanged",
            WinBioNative.E_ACCESSDENIED => "EnrollmentDenied",
            _ => "EnrollmentError"
        }),
        _ => T("EnrollmentError")
    };

    private void ShowProgress(EnrollmentProgress step)
    {
        if (step.Ready)
            ShowStage(Stage.Review, T("ReviewPrintHint"), step.Accepted);
        else
        {
            string hint = !_swipe ? step.Hint : step.Hint == "BadCapture" ? "BadSwipe" :
                step.Accepted == 0 ? "SwipeFinger" : "SwipeAgain";
            ShowStage(Stage.Capturing, T(hint), step.Accepted, step.Expected, step.Percent);
        }
    }

    private void ShowResult()
    {
        ShowStage(Stage.Done, _removed ? T("ReplaceDone") : F("EnrollmentDone", WinBioNative.GetSubFactorName(_slot)));
        PopulatePicker(_slot <= 10 ? _slot : (byte)0);
        Hands.Select(0);
        Hands.Highlight(_slot);
    }
}
