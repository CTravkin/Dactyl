using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BioKeyReset.Models;

namespace BioKeyReset.Services;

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

    public static async Task RestartAsync(BiometricDeviceInfo device, DeviceDiscoveryService discovery, WinBioService winBio)
    {
        if (!RestartSupported)
            throw new InvalidOperationException(T("SensorFailed"));

        DeviceDiscoveryService.RequirePresent(device);
        using var process = Process.Start(RestartCommand(device.InstanceId))
            ?? throw new InvalidOperationException(T("SensorFailed"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { throw new TimeoutException(T("SensorTimeout")); }
        if (RestartError(process.ExitCode) is string error)
            throw new InvalidOperationException($"PnPUtil ({process.ExitCode}) {T(error)}");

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
}
