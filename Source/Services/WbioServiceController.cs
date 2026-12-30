using System.Runtime.InteropServices;
using Dactyl.Native;

namespace Dactyl.Services;

internal sealed class MaintenanceBusyFailure() : InvalidOperationException(T("MaintenanceBusy"));

public sealed class WbioServiceController
{
    public const string ServiceName = "WbioSrvc";

    public (bool ok, uint state, string text) GetStatus()
    {
        IntPtr scm = AdvApi32Native.OpenSCManagerW(null, null, AdvApi32Native.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return (false, 0, $"OpenSCManager ({Marshal.GetLastWin32Error()})");

        try
        {
            IntPtr svc = AdvApi32Native.OpenServiceW(scm, ServiceName, AdvApi32Native.SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
                return (false, 0, $"OpenService ({Marshal.GetLastWin32Error()})");

            try
            {
                if (!AdvApi32Native.QueryServiceStatus(svc, out var status))
                    return (false, 0, $"QueryServiceStatus ({Marshal.GetLastWin32Error()})");

                return (true, status.dwCurrentState, AdvApi32Native.StateLabel(status.dwCurrentState));
            }
            finally
            {
                AdvApi32Native.CloseServiceHandle(svc);
            }
        }
        finally
        {
            AdvApi32Native.CloseServiceHandle(scm);
        }
    }

    internal void StartOrRestart(uint expectedState, Action<string> report) =>
        Exclusive(() =>
        {
            StartOrRestart(expectedState, () => EnsureStopped(report), () => EnsureStarted(), report);
            return true;
        });

    internal static void StartOrRestart(uint expectedState,
        Func<(bool ok, bool wasRunning, string message)> stop, Func<(bool ok, string message)> start,
        Action<string>? report = null)
    {
        if (expectedState == AdvApi32Native.SERVICE_STOPPED)
        {
            // A stale Start button must never stop a service that Windows started meanwhile.
            var result = start();
            if (!result.ok) throw new InvalidOperationException(result.message);
            return;
        }
        if (expectedState != AdvApi32Native.SERVICE_RUNNING)
            throw new InvalidOperationException(T("ServiceBusy"));

        // Reuse the same recovery path if the stop times out or is still pending.
        WithServiceStopped(() =>
        {
            var state = stop();
            return state.ok && !state.wasRunning ? (false, false, T("ServiceChanged")) : state;
        }, () => true, start, report);
    }

    internal T WhileStopped<T>(Func<T> action, Action<string> report) =>
        Exclusive(() => WithServiceStopped(() => EnsureStopped(report), action, () => EnsureStarted(), report));

    // WbioSrvc is shared across processes and logon sessions. Keep ownership
    // on this worker thread through the entire stop, operation and restore.
    internal const string MaintenanceGate = @"Global\Dactyl.WbioSrvc";
    private static Mutex OpenGate(string name)
    {
        try { return new Mutex(false, name); }
        // A different Windows account or integrity level may own the gate.
        catch (UnauthorizedAccessException) { throw new MaintenanceBusyFailure(); }
    }

    internal static T Exclusive<T>(Func<T> action, string name = MaintenanceGate)
    {
        using var gate = OpenGate(name);
        try
        {
            if (!gate.WaitOne(0)) throw new MaintenanceBusyFailure();
        }
        catch (AbandonedMutexException)
        {
            // The previous process exited with unknown service and device state.
            gate.ReleaseMutex();
            throw new InvalidOperationException(Strings.T("ServiceChanged"));
        }
        try { return action(); }
        finally { gate.ReleaseMutex(); }
    }

    internal static T WithServiceStopped<T>(Func<(bool ok, bool wasRunning, string message)> stop,
        Func<T> action, Func<(bool ok, string message)> restore, Action<string>? report = null)
    {
        var state = stop();
        Exception? failure = null;
        try
        {
            if (!state.ok) throw new InvalidOperationException(state.message);
            if (state.wasRunning) report?.Invoke($"WbioSrvc: {Strings.T("Stopped")}");
            return action();
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            // Auch ein fehlgeschlagener Stopp kann noch ausstehen.
            if (state.wasRunning)
            {
                var result = restore();
                if (!result.ok)
                    throw new InvalidOperationException(
                        $"{failure?.Message} {Strings.T("RestoreFailed")} {result.message}".Trim(), failure);
                report?.Invoke(Strings.T("LogServiceRestored"));
            }
        }
    }

    private (bool ok, bool wasRunning, string message) EnsureStopped(Action<string> report, int timeoutMs = 15000)
    {
        IntPtr scm = AdvApi32Native.OpenSCManagerW(null, null, AdvApi32Native.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return (false, false, $"OpenSCManager (Win32 {Marshal.GetLastWin32Error()})");

        try
        {
            IntPtr svc = AdvApi32Native.OpenServiceW(scm, ServiceName,
                AdvApi32Native.SERVICE_QUERY_STATUS | AdvApi32Native.SERVICE_STOP);
            if (svc == IntPtr.Zero)
                return (false, false, $"OpenService({ServiceName}) (Win32 {Marshal.GetLastWin32Error()}).");

            try
            {
                if (!AdvApi32Native.QueryServiceStatus(svc, out var status))
                    return (false, false, $"QueryServiceStatus (Win32 {Marshal.GetLastWin32Error()}).");

                if (status.dwCurrentState == AdvApi32Native.SERVICE_STOPPED)
                    return (true, false, T("Stopped"));

                if (status.dwCurrentState != AdvApi32Native.SERVICE_RUNNING)
                    return (false, false, T("ServiceBusy"));

                report("ControlService(WbioSrvc, STOP)");
                long requested = Environment.TickCount64;
                if (!AdvApi32Native.ControlService(svc, AdvApi32Native.SERVICE_CONTROL_STOP, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    return (false, true, $"ControlService(WbioSrvc, STOP) (Win32 {err}).");
                }

                var deadline = Environment.TickCount64 + timeoutMs;
                do
                {
                    Thread.Sleep(200);
                    if (!AdvApi32Native.QueryServiceStatus(svc, out status))
                        return (false, true, $"QueryServiceStatus (Win32 {Marshal.GetLastWin32Error()}).");
                    if (status.dwCurrentState == AdvApi32Native.SERVICE_STOPPED)
                        return (true, true, T("Stopped"));
                } while (Environment.TickCount64 < deadline);

                report($"WbioSrvc: {AdvApi32Native.StateLabel(status.dwCurrentState)}, " +
                    $"CheckPoint={status.dwCheckPoint}, WaitHint={status.dwWaitHint} ms, " +
                    $"STOP={Environment.TickCount64 - requested} ms");
                return (false, true, $"{T("StopTimeout")} ({AdvApi32Native.StateLabel(status.dwCurrentState)}).");
            }
            finally
            {
                AdvApi32Native.CloseServiceHandle(svc);
            }
        }
        finally
        {
            AdvApi32Native.CloseServiceHandle(scm);
        }
    }

    private (bool ok, string message) EnsureStarted(int timeoutMs = 15000)
    {
        IntPtr scm = AdvApi32Native.OpenSCManagerW(null, null, AdvApi32Native.SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return (false, $"OpenSCManager (Win32 {Marshal.GetLastWin32Error()}).");

        try
        {
            IntPtr svc = AdvApi32Native.OpenServiceW(scm, ServiceName,
                AdvApi32Native.SERVICE_QUERY_STATUS | AdvApi32Native.SERVICE_START);
            if (svc == IntPtr.Zero)
                return (false, $"OpenService({ServiceName}) (Win32 {Marshal.GetLastWin32Error()}).");

            try
            {
                if (!AdvApi32Native.QueryServiceStatus(svc, out var status))
                    return (false, $"QueryServiceStatus (Win32 {Marshal.GetLastWin32Error()}).");

                var stopDeadline = Environment.TickCount64 + timeoutMs;
                while (status.dwCurrentState == AdvApi32Native.SERVICE_STOP_PENDING)
                {
                    if (Environment.TickCount64 >= stopDeadline)
                        return (false, T("StopTimeout"));
                    Thread.Sleep(200);
                    if (!AdvApi32Native.QueryServiceStatus(svc, out status))
                        return (false, $"QueryServiceStatus (Win32 {Marshal.GetLastWin32Error()}).");
                }

                if (status.dwCurrentState == AdvApi32Native.SERVICE_RUNNING)
                    return (true, T("Running"));

                if (status.dwCurrentState != AdvApi32Native.SERVICE_START_PENDING)
                {
                    if (!AdvApi32Native.StartServiceW(svc, 0, IntPtr.Zero))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != AdvApi32Native.ERROR_SERVICE_ALREADY_RUNNING)
                            return (false, $"StartService(WbioSrvc) (Win32 {err}).");
                    }
                }

                var deadline = Environment.TickCount64 + timeoutMs;
                while (Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(200);
                    if (AdvApi32Native.QueryServiceStatus(svc, out status) &&
                        status.dwCurrentState == AdvApi32Native.SERVICE_RUNNING)
                    {
                        return (true, T("Running"));
                    }
                }

                return (false, $"{T("StartTimeout")} ({AdvApi32Native.StateLabel(status.dwCurrentState)}).");
            }
            finally
            {
                AdvApi32Native.CloseServiceHandle(svc);
            }
        }
        finally
        {
            AdvApi32Native.CloseServiceHandle(scm);
        }
    }
}
