using System.Windows;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl;

public partial class ConfirmationDialog : Window
{
    internal ConfirmationDialog(BiometricDeviceInfo? device, string title, string message)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowTitleBarTheme(this, ThemeService.IsLight);
        Title = title;
        if (device == null) ReaderLine.Visibility = Visibility.Collapsed;
        else Reader.Text = device.SelectionLabel ?? device.DisplayName;
        Prompt.Text = message;
    }

    private void SetAction(string key)
    {
        Decline.Content = T("Cancel");
        Accept.Content = T(key);
        Decline.Style = (Style)FindResource("SecondaryButton");
        Accept.Style = (Style)FindResource("PrimaryButton");
    }

    internal static bool DeletePrint(EnrolledFingerItem item, string account, BiometricDeviceInfo device) =>
        DeleteDialog(item, account, device: device).Confirm();

    internal static ConfirmationDialog DeleteDialog(EnrolledFingerItem item, string account, bool replace = false,
        BiometricDeviceInfo? device = null)
    {
        var dialog = new ConfirmationDialog(device, T(replace ? "DeleteToReplace" : "DeleteFinger"),
            T(replace ? "ReplaceWarning" : "DeleteWarning"));
        dialog.Account.Content = account;
        dialog.Account.Visibility = Visibility.Visible;
        dialog.PrintCard.DataContext = item;
        dialog.PrintCard.Visibility = Visibility.Visible;
        dialog.SetAction(replace ? "Replace" : "Delete");
        dialog.Accept.Style = (Style)dialog.FindResource("DangerButton");
        return dialog;
    }

    internal static ConfirmationDialog RestartDialog(BiometricDeviceInfo? device)
    {
        bool service = device == null;
        var dialog = new ConfirmationDialog(device,
            T(service ? "RestartService" : "SoftTitle"), T(service ? "ServicePrompt" : "RestartPrompt"));
        if (service) dialog.Warning.Margin = new Thickness(0);
        dialog.SetAction("ServiceRestart");
        return dialog;
    }

    internal static bool Restart(BiometricDeviceInfo? device) => RestartDialog(device).Confirm();

    internal static ConfirmationDialog InstallDialog(BiometricDeviceInfo device, DriverOffer offer)
    {
        var dialog = new ConfirmationDialog(device, T("InstallDriver"), T("InstallPrompt"));
        dialog.SetAction("Install");
        dialog.Versions.Visibility = Visibility.Visible;
        dialog.CurrentVersion.Text = F("CurrentVersion", device.DriverLabel);
        dialog.NextVersion.Text = F("NextVersion", offer.Label);
        if (offer.Version == null) dialog.Package.Visibility = Visibility.Collapsed;
        else dialog.Package.Text = offer.Title;
        if (offer.Terms.Length > 0)
        {
            dialog.Agreement.Visibility = Visibility.Visible;
            dialog.Terms.Text = offer.Terms;
        }
        return dialog;
    }

    internal static bool Install(BiometricDeviceInfo device, DriverOffer offer) =>
        !offer.MissingTerms && !offer.AmbiguousTarget && InstallDialog(device, offer).Confirm();

    private bool Confirm()
    {
        Owner = Application.Current.MainWindow;
        return ShowDialog() == true;
    }

    internal static ConfirmationDialog MaintenanceDialog(BiometricDeviceInfo device, string action)
    {
        var (title, prompt) = action switch
        {
            "Read" => ("ReadStorage", T("ReadPrompt")),
            "IndicatorOn" or "IndicatorOff" => ("Indicator", T("IndicatorTip")),
            "Clear" => ("EraseTitle", T("ErasePrompt")),
            "ResetOwner" => ("OwnershipTitle", T("OwnerPrompt")),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        bool indicator = action is "IndicatorOn" or "IndicatorOff";
        var dialog = new ConfirmationDialog(device, indicator ? $"{T(title)} · {T(action)}" : T(title), prompt);
        dialog.SetAction(indicator ? "ChangeIndicator" : action);
        if (action is "Clear" or "ResetOwner") dialog.Accept.Style = (Style)dialog.FindResource("DangerButton");
        if (action == "ResetOwner")
        {
            dialog.ResetPanel.Visibility = Visibility.Visible;
            dialog.Accept.IsEnabled = false;
        }
        return dialog;
    }

    internal static bool Maintenance(BiometricDeviceInfo device, string action) =>
        MaintenanceDialog(device, action).Confirm();

    private bool CanConfirm => ResetPanel.Visibility != Visibility.Visible || ResetToken.Text.Equals("RESET", StringComparison.OrdinalIgnoreCase);
    private void ClearResetToken(object sender, RoutedEventArgs e)
    {
        ResetToken.Clear();
        ResetToken.Focus();
    }

    private void OnTokenChanged(object sender, RoutedEventArgs e) => Accept.IsEnabled = CanConfirm;
    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (CanConfirm) DialogResult = true;
    }
}
