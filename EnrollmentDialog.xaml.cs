using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BioKeyReset.Models;
using BioKeyReset.Native;
using BioKeyReset.Services;

namespace BioKeyReset;

public partial class EnrollmentDialog : Window
{
    private enum Stage { Choosing, Capturing, Review, Saving, Done, Failed }
    private readonly WinBioService _service;
    private readonly BiometricDeviceInfo _device;
    private readonly string _sid = WinBioService.CurrentSid;
    private IReadOnlyList<EnrolledFingerItem> _items;
    private Stage _stage;
    private TaskCompletionSource? _approval;
    private CancellationTokenSource? _capture;
    private byte _slot;
    internal bool Started { get; private set; }

    internal EnrollmentDialog(WinBioService service, BiometricDeviceInfo device, string account,
        IReadOnlyList<EnrolledFingerItem> items, byte choice)
    {
        InitializeComponent();
        _service = service;
        _device = device;
        _items = items;
        Account.Text = account;
        Account.ToolTip = account;
        Hands.Chosen += slot => Picker.SelectedIndex = Picker.SelectedIndex == slot ? 0 : slot;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this,
            ThemeService.ResolveIsLight(ThemeService.LoadSettings().Theme));
        Closing += (_, e) =>
        {
            if (_capture == null) return;
            e.Cancel = true;
            if (_stage != Stage.Saving) _capture.Cancel();
        };
        Deactivated += (_, _) =>
        {
            if (_stage == Stage.Capturing) _capture?.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Picker.IsDropDownOpen) Close();
        };
        Choose(choice);
    }

    private void ShowStage(Stage stage, string hint, int? accepted = null)
    {
        _stage = stage;
        StageLabel.Text = T(stage switch
        {
            Stage.Choosing => "PickFinger",
            Stage.Capturing => "ScanningPrint",
            Stage.Review => "CaptureComplete",
            Stage.Saving => "SavingPrint",
            Stage.Done => "EnrollmentFinished",
            _ => "Error"
        });
        StageBadge.SetResourceReference(Border.BackgroundProperty, stage switch
        {
            Stage.Done => "SuccessBgBrush",
            Stage.Failed => "DangerBgBrush",
            _ => "SurfaceAltBrush"
        });
        StageLabel.SetResourceReference(TextBlock.ForegroundProperty, stage switch
        {
            Stage.Done => "SuccessTextBrush",
            Stage.Failed => "DangerTextBrush",
            _ => "TextPrimaryBrush"
        });
        Hint.Text = hint;
        Touches.Visibility = accepted.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Touches.Text = accepted.HasValue ? F("AcceptedTouches", accepted.Value) : string.Empty;
        Hands.IsEnabled = Picker.IsEnabled = stage == Stage.Choosing;
        Meter.Visibility = stage is Stage.Choosing or Stage.Failed ? Visibility.Hidden : Visibility.Visible;
        Primary.Visibility = stage == Stage.Capturing ? Visibility.Collapsed : Visibility.Visible;
        Primary.IsEnabled = Secondary.IsEnabled = stage != Stage.Saving;
        Primary.Content = T(stage switch
        {
            Stage.Choosing => "BeginCapture",
            Stage.Review or Stage.Saving => "SavePrint",
            _ => "Done"
        });
        Secondary.Content = T(stage == Stage.Done ? "AddAnother" : "Cancel");
        Secondary.Visibility = stage == Stage.Failed || (stage == Stage.Done &&
            !Enumerable.Range(0, 11).Any(i => WinBioService.ChooseSlot(_items, (byte)i) != 0))
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Choose(byte choice)
    {
        ShowStage(Stage.Choosing, T("ChoosePrintHint"));
        Hands.Populate(_items, true);
        Picker.Items.Clear();
        Picker.Items.Add(new ComboBoxItem { Content = T("NoFinger") });
        for (byte slot = 1; slot <= 10; slot++)
        {
            bool free = WinBioService.ChooseSlot(_items, slot) != 0;
            Picker.Items.Add(new ComboBoxItem
            {
                Content = WinBioNative.GetSubFactorName(slot) + (free ? "" : " · " + T("Taken")),
                IsEnabled = free
            });
        }
        Picker.SelectedIndex = WinBioService.ChooseSlot(_items, choice) == 0 ? 0 : choice;
    }

    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_stage != Stage.Choosing || Picker.SelectedIndex < 0) return;
        byte choice = (byte)Picker.SelectedIndex;
        Hands.Select(choice);
        _slot = WinBioService.ChooseSlot(_items, choice);
        Primary.IsEnabled = _slot != 0;
        Picker.ToolTip = choice == 0 ? null : T("DeselectHint");
        Hint.Text = _slot == 0 ? T("NoNumbers") : choice == 0 ? T("ChoosePrintHint") : F("StartPrintHint", T("BeginCapture"));
    }

    private void OnSecondary(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Done) Choose(0);
        else Close();
    }

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_stage is Stage.Done or Stage.Failed) { Close(); return; }
        if (_stage == Stage.Review)
        {
            ShowStage(Stage.Saving, T("WaitPrintHint"));
            _approval!.SetResult();
            return;
        }
        if (_stage != Stage.Choosing || _slot == 0) return;
        Started = true;
        ShowStage(Stage.Capturing, T("Touch"));
        Hands.Select((byte)Picker.SelectedIndex);
        Secondary.Focus();
        Meter.Value = 0;
        Meter.IsIndeterminate = true;
        using var capture = new CancellationTokenSource();
        _capture = capture;
        var approval = _approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<EnrollmentProgress>(step =>
        {
            if (_capture != capture || capture.IsCancellationRequested || _stage != Stage.Capturing) return;
            ShowProgress(step);
        });
        try
        {
            _items = await Task.Run(() => _service.Enroll(_device, _slot, _sid, progress, approval.Task, capture.Token), capture.Token);
            ShowResult();
        }
        catch (Exception) when (capture.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ShowStage(Stage.Failed, ex.Message);
        }
        finally
        {
            _capture = null;
            _approval = null;
            Meter.IsIndeterminate = false;
            if (capture.IsCancellationRequested) Close();
        }
    }

    private void ShowProgress(EnrollmentProgress step)
    {
        Meter.IsIndeterminate = step.Percent == null;
        Meter.Value = step.Percent ?? 0;
        if (step.Ready)
            ShowStage(Stage.Review, T("ReviewPrintHint"), step.Accepted);
        else
            ShowStage(Stage.Capturing, T(step.Hint), step.Accepted);
    }

    private void ShowResult()
    {
        Hands.Populate(_items, true);
        Hands.Highlight(_slot);
        ShowStage(Stage.Done, F("EnrollmentDone", WinBioNative.GetSubFactorName(_slot)));
    }
}
