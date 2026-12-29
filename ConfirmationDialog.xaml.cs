using System.Windows;
using BioKeyReset.Models;
using BioKeyReset.Services;

namespace BioKeyReset;

public partial class ConfirmationDialog : Window
{
    internal ConfirmationDialog(BiometricDeviceInfo device, string title, string message)
        : this($"{device.DisplayName}\n{device.InstanceId}\n{T("Driver")} {device.DriverVersion}", title, message)
    {
    }

    internal ConfirmationDialog(string subject, string title, string message)
    {
        InitializeComponent();
        Title = title;
        Reader.Text = subject;
        Prompt.Text = message;
    }

    private void SetAction(string key)
    {
        Decline.Content = T("Cancel");
        Accept.Content = T(key);
        Decline.Style = (Style)FindResource("SecondaryButton");
        Accept.Style = (Style)FindResource("PrimaryButton");
    }

    internal static bool DeletePrint(EnrolledFingerItem item, string account) => DeleteDialog(item, account).Confirm();

    internal static ConfirmationDialog DeleteDialog(EnrolledFingerItem item, string account, bool replace = false)
    {
        var dialog = new ConfirmationDialog(string.Empty, T(replace ? "DeleteToReplace" : "DeleteFinger"),
            T(replace ? "ReplaceWarning" : "DeleteWarning"));
        dialog.Reader.Visibility = Visibility.Collapsed;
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
        var dialog = new ConfirmationDialog(device?.DisplayName ?? "",
            T(service ? "RestartService" : "SoftTitle"), T(service ? "ServicePrompt" : "RestartPrompt"));
        if (service)
        {
            dialog.Reader.Visibility = Visibility.Collapsed;
            dialog.Warning.Margin = new Thickness(0);
        }
        dialog.SetAction("ServiceRestart");
        return dialog;
    }

    internal static bool Restart(BiometricDeviceInfo? device) => RestartDialog(device).Confirm();

    internal static ConfirmationDialog InstallDialog(BiometricDeviceInfo device, DriverOffer offer)
    {
        var dialog = new ConfirmationDialog(device.DisplayName, T("InstallDriver"), T("InstallPrompt"));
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
        !offer.MissingTerms && InstallDialog(device, offer).Confirm();

    private bool Confirm()
    {
        Owner = Application.Current.MainWindow;
        return ShowDialog() == true;
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
