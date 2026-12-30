using System.Runtime.InteropServices;
using System.Windows;
using Dactyl.Diagnostics;
using Dactyl.Services;

namespace Dactyl;

public partial class App : Application
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private Mutex? _running;
    protected override void OnExit(ExitEventArgs e)
    {
        _running?.Dispose();
        base.OnExit(e);
    }

    private const int ATTACH_PARENT_PROCESS = -1;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.FirstOrDefault() == MaintenanceSession.Switch)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int status;
            try { status = await MaintenanceSession.ServeAsync(e.Args); }
            catch (System.IO.EndOfStreamException) { status = 0; }
            catch (OperationCanceledException) { status = 0; }
            catch (Exception) { status = 1; } // Invalid peer or broken session. Never open a second UI.
            Shutdown(status);
            return;
        }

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

        try { _running = new Mutex(false, @"Local\CTravkin.Dactyl.Running"); }
        catch (UnauthorizedAccessException) { /* An elevated instance may already hold the installer guard. */ }
        var settings = ThemeService.LoadSettings();
        ThemeService.ApplyTheme(settings.Theme);

        var window = new MainWindow(settings);
        MainWindow = window;
        window.Show();
    }
}
