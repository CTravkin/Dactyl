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
        Account.Text = $"{T("Account")}   {account}";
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

    private void Choose(byte choice)
    {
        _stage = Stage.Choosing;
        Hands.IsEnabled = Picker.IsEnabled = true;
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
        Secondary.Visibility = Primary.Visibility = Visibility.Visible;
        Secondary.Content = T("Cancel");
        Primary.Content = T("BeginCapture");
        Meter.Visibility = Visibility.Hidden;
        Picker.SelectedIndex = WinBioService.ChooseSlot(_items, choice) == 0 ? 0 : choice;
    }

    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (_stage != Stage.Choosing || Picker.SelectedIndex < 0) return;
        byte choice = (byte)Picker.SelectedIndex;
        Hands.Select(choice);
        _slot = WinBioService.ChooseSlot(_items, choice);
        Primary.IsEnabled = _slot != 0;
        Hint.Text = T(_slot == 0 ? "NoNumbers" : choice == 0 ? "AnonymousHint" : "DeselectHint");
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
            _stage = Stage.Saving;
            Primary.IsEnabled = Secondary.IsEnabled = false;
            Hint.Text = T("SavingPrint");
            _approval!.SetResult();
            return;
        }
        if (_stage != Stage.Choosing || _slot == 0) return;
        Started = true;
        _stage = Stage.Capturing;
        Hands.IsEnabled = Picker.IsEnabled = false;
        Hands.Select((byte)Picker.SelectedIndex);
        Primary.Visibility = Visibility.Collapsed;
        Secondary.Focus();
        Meter.Visibility = Visibility.Visible;
        Meter.Value = 0;
        Meter.IsIndeterminate = true;
        Hint.Text = T("Touch");
        using var capture = new CancellationTokenSource();
        _capture = capture;
        var approval = _approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<EnrollmentProgress>(step =>
        {
            if (_capture != capture || capture.IsCancellationRequested || _stage != Stage.Capturing) return;
            Hint.Text = T(step.Hint) + Environment.NewLine + F("AcceptedTouches", step.Accepted);
            Meter.IsIndeterminate = step.Percent == null;
            Meter.Value = step.Percent ?? 0;
            if (!step.Ready) return;
            _stage = Stage.Review;
            Primary.Content = T("SavePrint");
            Primary.Visibility = Visibility.Visible;
        });
        try
        {
            _items = await Task.Run(() => _service.Enroll(_device, _slot, _sid, progress, approval.Task, capture.Token), capture.Token);
            _stage = Stage.Done;
            Hands.Populate(_items, true);
            Hands.Highlight(_slot);
            Hint.Text = F("EnrollmentDone", WinBioNative.GetSubFactorName(_slot));
            Secondary.Content = T("AddAnother");
            if (!Enumerable.Range(0, 11).Any(i => WinBioService.ChooseSlot(_items, (byte)i) != 0))
                Secondary.Visibility = Visibility.Collapsed;
        }
        catch (Exception) when (capture.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _stage = Stage.Failed;
            Hint.Text = ex.Message;
            Meter.Visibility = Visibility.Hidden;
            Secondary.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _capture = null;
            _approval = null;
            Meter.IsIndeterminate = false;
            Primary.Visibility = Visibility.Visible;
            Primary.IsEnabled = Secondary.IsEnabled = true;
            Primary.Content = T("Done");
            if (capture.IsCancellationRequested) Close();
        }
    }
}
