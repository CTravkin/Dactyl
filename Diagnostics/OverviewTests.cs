using System.Windows;
using System.Windows.Threading;
using BioKeyReset.Models;
using BioKeyReset.Native;
using BioKeyReset.Services;
using BioKeyReset.ViewModels;

namespace BioKeyReset.Diagnostics;

internal static class OverviewTests
{
    internal static void Run(MainWindow window, MainViewModel vm, Action<string, bool> test)
    {
        void Bind() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        void Check(string name, bool ok) => test($"{vm.ThemeMode} {name}", ok);
        Check("Biometric policy source", HelloSettings.Policy(1, 2, false).Managed &&
            !HelloSettings.Policy(0, 3, true).Managed && HelloSettings.Policy(0, 0, false).Value == "—" &&
            HelloSettings.Policy(1, 1, true).Key == "Allowed");
        Check("Refresh uses a system icon with an accessible label", window.RefreshIcon.Text == "\uE72C" &&
            window.RefreshIcon.FontFamily.Source.Contains("Segoe Fluent Icons") &&
            System.Windows.Automation.AutomationProperties.GetName(window.RefreshButton) == vm.RefreshText);
        var content = (FrameworkElement)window.Content;
        foreach (var width in new[] { 764, 1324 })
        {
            var size = new Size(width, 493);
            var origin = new Point(204 + Math.Max(0, width - 1028) / 2.0, 16);
            foreach (var (page, title) in new[]
            {
                ("Overview", window.OverviewTitle), ("Fingers", window.Fingers.PageTitle),
                ("Reset", window.MaintenanceTitle), ("Log", window.LogTitle), ("Settings", window.SettingsTitle)
            })
            {
                vm.ActivePage = page;
                Bind();
                content.InvalidateMeasure();
                content.Measure(size);
                content.Arrange(new Rect(size));
                content.UpdateLayout();
                var actual = title.TranslatePoint(new Point(), content);
                Check($"{page} heading at width {width} ({actual}, {title.ActualHeight})", title.ActualHeight >= 32 && (actual - origin).Length < 0.1);
            }
        }
        vm.IsOverviewPage = true;
        Bind();
        Check("No reader card without a device", window.ScannerPanel.Visibility == Visibility.Collapsed);
        window.HelloCard.Command.Execute(window.HelloCard.CommandParameter);
        Check("Hello navigation", vm.IsFingersPage);
        window.ReaderCard.Command.Execute(window.ReaderCard.CommandParameter);
        Check("Reader navigation", vm.IsResetPage);
        vm.Feedback(MainViewModel.Area.Service, "ServiceStarted");
        Bind();
        Check("Off-page result goes to toast", vm.ShowToast && window.ToastHost.Visibility == Visibility.Visible &&
            vm.ToastText == T("ServiceStarted"));
        vm.DismissCommand.Execute(null);
        var original = vm.InView;
        vm.InView = _ => true;
        vm.IsOverviewPage = true;
        vm.SetServiceStatus(AdvApi32Native.SERVICE_RUNNING, T("Running"));
        vm.Feedback(MainViewModel.Area.Service, "ServiceRestarted");
        Bind();
        Check("Inline notice replaces badge without duplicate toast",
            !vm.ShowToast && window.ServiceBadge.Text == T("ServiceRestarted"));
        vm.SetServiceStatus(0, "technical details");
        Check("Unknown status has hint", vm.ServiceText == T("Unknown") && vm.ServiceHint == T("UnknownState"));
        vm.InView = _ => false;
        vm.Feedback(MainViewModel.Area.Service, "ServiceFailed", true);
        Check("Offscreen warning", vm.ShowToast && vm.ToastWarning);
        vm.DismissCommand.Execute(null);
        vm.InView = original;
        vm.IsOverviewPage = true;
        var completed = vm.RunAsync(T("Refreshing"), () => Task.CompletedTask, MainViewModel.Area.Refresh);
        Check("Ordinary refresh stays quiet", completed.IsCompletedSuccessfully && !vm.ShowToast && !vm.Refreshing);
        var unplugged = vm.RunAsync("Sensor", () => throw new InvalidOperationException(T("Disconnected")),
            MainViewModel.Area.Sensor);
        Bind();
        Check("Disconnect hides reader and raises one toast", unplugged.IsCompletedSuccessfully &&
            !vm.HasDevice && window.ScannerPanel.Visibility == Visibility.Collapsed &&
            vm.ShowToast && vm.ToastText == T("Disconnected") && vm.WindowsHelloCountText == "—");
        vm.DismissCommand.Execute(null);

        var device = new BiometricDeviceInfo { DisplayName = "Another reader", DriverVersion = "1.0" };
        var restart = ConfirmationDialog.RestartDialog(null);
        Check("No technical service heading", restart.Title == T("RestartService") &&
            restart.Reader.Visibility == Visibility.Collapsed && restart.Decline.IsDefault);
        restart.Close();
        var sensor = ConfirmationDialog.RestartDialog(device);
        Check("Reader from selected device", sensor.Reader.Text == device.DisplayName);
        sensor.Close();
        var offer = new DriverOffer("id", 1, "hw", "Driver 2.0.0.0", null, "Sample terms", false);
        var missing = offer with { MissingTerms = true, Terms = "" };
        vm.DriverOffers.Add(missing);
        vm.Offer = missing;
        Check("Offer selected without implicit installation", vm.CanShowInstall && !vm.CanShowCheck &&
            !vm.InstallDriverCommand.CanExecute(missing));
        vm.DriverOffers.Add(offer);
        vm.Offer = offer;
        Check("Manual selection between packages", vm.MultipleOffers && vm.Offer == offer);
        vm.Offer = null;
        vm.DriverOffers.Clear();
        var dialog = ConfirmationDialog.InstallDialog(device, offer);
        Check("Terms in same window", dialog.Terms.Text == offer.Terms &&
            dialog.Agreement.Visibility == Visibility.Visible && dialog.Decline.IsCancel &&
            dialog.CurrentVersion.Text.EndsWith("1.0") && dialog.NextVersion.Text.EndsWith("2.0.0.0"));
        dialog.Close();
        var accepted = ConfirmationDialog.InstallDialog(device, offer with { Terms = "" });
        Check("No agreement when already accepted", accepted.Agreement.Visibility == Visibility.Collapsed);
        accepted.Close();
    }
}
