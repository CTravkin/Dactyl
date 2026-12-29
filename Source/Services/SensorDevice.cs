using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Dactyl.Models;

namespace Dactyl.Services;

internal static class SensorDevice
{
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

    public static string Status(string instanceId) => Status(instanceId, out _);

    internal static string Status(string instanceId, out uint? problemCode)
    {
        problemCode = null;
        // A null or empty ID would resolve to the root device.
        if (string.IsNullOrWhiteSpace(instanceId)) return "Unknown";
        uint result = CM_Locate_DevNodeW(out uint node, instanceId, 0);
        const uint noSuchDevNode = 0x0D;
        if (result == noSuchDevNode) return "SensorMissing";
        if (result != 0 || CM_Get_DevNode_Status(out uint flags, out uint problem, node, 0) != 0)
            return "Unknown";
        problemCode = problem;
        return StatusKey(flags, problem);
    }

    internal static string StatusKey(uint flags, uint problem)
    {
        const uint started = 0x08, needRestart = 0x100, hasProblem = 0x400;
        if ((flags & needRestart) != 0) return "SensorReboot";
        if ((flags & hasProblem) != 0)
            return problem switch
            {
                14 => "SensorReboot",
                22 => "SensorDisabled",
                _ => "Error"
            };
        return (flags & started) != 0 ? "Running" : "NotReady";
    }

    internal static ProcessStartInfo RestartCommand(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId[0] is '/' or '-' ||
            instanceId.IndexOfAny(['*', '?', '\0']) >= 0)
            throw new InvalidOperationException(T("ReaderChanged"));
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "/restart-device", instanceId }
        };
    }

    internal static string? RestartError(int code) => code switch
    {
        0 => null,
        5 => "Denied",
        3010 => "SensorReboot",
        _ => "SensorFailed"
    };

    internal static bool RestartSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    public static async Task RestartAsync(BiometricDeviceInfo device, DeviceDiscoveryService discovery,
        WinBioService winBio, Action onTimeout)
    {
        if (!RestartSupported)
            throw new InvalidOperationException(T("SensorFailed"));

        int exitCode = await RunRestartAsync(token =>
        {
            DeviceDiscoveryService.RequirePresent(device);
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(RestartCommand(device.InstanceId))
                ?? throw new InvalidOperationException(T("SensorFailed"));
            process.WaitForExit();
            return process.ExitCode;
        }, TimeSpan.FromSeconds(30), onTimeout);
        if (RestartError(exitCode) is string error)
            throw new InvalidOperationException($"PnPUtil ({exitCode}) {T(error)}");

        await Task.Run(() => WaitForReaderAsync(device, discovery, winBio));
    }

    private static async Task WaitForReaderAsync(BiometricDeviceInfo device, DeviceDiscoveryService discovery,
        WinBioService winBio)
    {
        // PnP can finish before the biometric interface and its new WinBio unit are visible.
        var elapsed = Stopwatch.StartNew();
        do
        {
            await Task.Delay(350);
            if (Status(device.InstanceId) != "Running" ||
                discovery.EnumerateReaders().Count(d => DeviceDiscoveryService.SameReader(device, d)) != 1)
                continue;
            if (device.WinBioUnitId == null) return;
            try
            {
                if (WinBioService.MatchUnit(device.InstanceId, winBio.EnumUnits()) != null) return;
            }
            catch (WinBioFailure) { /* The service can still be attaching the sensor. */ }
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(10));
        // Refresh the actual device and WinBio state before reporting the result.
    }

    internal static async Task<int> RunRestartAsync(Func<CancellationToken, int> restart, TimeSpan timeout,
        Action onTimeout, string gate = WbioServiceController.MaintenanceGate)
    {
        // WaitForExit must outlive the UI deadline. Releasing the mutex while
        // PnPUtil is still working would allow overlapping driver operations.
        using var deadline = new CancellationTokenSource(timeout);
        var token = deadline.Token;
        var worker = Task.Run(() => WbioServiceController.Exclusive(() => restart(token), gate), token);
        try { return await worker.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Report the deadline on the dispatcher, but keep the operation
            // busy (including deferred window close) until the child exits.
            int result;
            try { if (!worker.IsCompleted) onTimeout(); }
            finally
            {
                try { result = await worker; }
                catch (OperationCanceledException) when (worker.IsCanceled)
                {
                    throw new TimeoutException(T("SensorTimeout"));
                }
            }
            return result;
        }
    }
}
