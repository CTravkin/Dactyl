using System.Runtime.InteropServices;
using System.Windows;
using Dactyl.Diagnostics;
using Dactyl.Services;

namespace Dactyl;

public partial class App : Application
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private const int ATTACH_PARENT_PROCESS = -1;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            var (ok, report) = SelfTestRunner.RunAll();
            Console.WriteLine(report);
            Shutdown(ok ? 0 : 1);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase)))
        {
            AttachConsole(ATTACH_PARENT_PROCESS);
            Strings.Apply(ThemeService.LoadSettings().Language);
            try
            {
                var (ok, report) = SelfTestRunner.RunReadOnlyProbe();
                Console.WriteLine(report);
                Shutdown(ok ? 0 : 1);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"{T("ActionFailed")} ({Journal.Error(ex)})");
                Shutdown(1);
            }
            return;
        }

        var settings = ThemeService.LoadSettings();
        ThemeService.ApplyTheme(settings.Theme);

        var window = new MainWindow(settings);
        MainWindow = window;
        window.Show();
    }
}
