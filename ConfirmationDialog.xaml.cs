using System.Windows;
using BioKeyReset.Models;

namespace BioKeyReset;

public partial class ConfirmationDialog : Window
{
    internal ConfirmationDialog(BiometricDeviceInfo device, string title, string message)
    {
        InitializeComponent();
        Title = title;
        Reader.Text = $"{device.DisplayName}\n{device.InstanceId}\n{T("Driver")} {device.DriverVersion}";
        Prompt.Text = message;
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
