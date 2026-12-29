using System.Runtime.InteropServices;
using Dactyl.Models;
using Dactyl.Native;

namespace Dactyl.Services;

internal sealed class MaintenanceFailure(Exception cause)
    : InvalidOperationException(cause.Message, cause);

public sealed class SynapticsIoctlService
{
    private readonly WbioServiceController _wbioController;
    private readonly Action<LogLevel, string> _log;

    public SynapticsIoctlService(WbioServiceController wbioController, Action<LogLevel, string> log)
    {
        _wbioController = wbioController;
        _log = log;
    }

    private T ExecuteExclusive<T>(BiometricDeviceInfo device, Func<IntPtr, T> action)
    {
        if (string.IsNullOrWhiteSpace(device.DevicePath) || string.IsNullOrWhiteSpace(device.InstanceId))
            throw new InvalidOperationException(Strings.T("NoPath"));

        DeviceDiscoveryService.RequirePresent(device);
        return _wbioController.WhileStopped(() =>
        {
            var handle = OpenDeviceWithRetry(device.DevicePath);
            if (handle == Kernel32Native.INVALID_HANDLE_VALUE)
                throw new InvalidOperationException(ExplainOpenError(Marshal.GetLastWin32Error()));
            try
            {
                DeviceDiscoveryService.RequirePresent(device);
                return action(handle);
            }
            finally
            {
                Kernel32Native.CloseHandle(handle);
            }
        }, message => _log(LogLevel.Info, message));
    }

    private static void RequireVendorDevice(BiometricDeviceInfo device)
    {
        if (!device.SupportsSyna123Ioctls || !SynapticsIoctls.IsSyna123Supported(device.InstanceId))
            throw new InvalidOperationException(T("ITOnly"));
    }

    internal (WbdiReading Sensor, ChipCountResult? Count) ReadScanner(BiometricDeviceInfo device, bool counter)
    {
        if (counter)
        {
            RequireVendorDevice(device);
            if (!SynapticsIoctls.KnownCounter(device.VidPid, device.DriverVersion))
                throw new InvalidOperationException(T("CountUnconfirmed"));
        }
        return ExecuteExclusive(device, handle => (
            new WbdiSensor(handle, _log).Read(),
            counter ? QueryAllRecordsCountOnHandle(handle, device) : null));
    }

    internal WbdiReading SetIndicator(BiometricDeviceInfo device, bool enabled) =>
        ExecuteExclusive(device, handle => new WbdiSensor(handle, _log).SetIndicator(enabled));

    private ChipCountResult QueryAllRecordsCountOnHandle(IntPtr handle, BiometricDeviceInfo device)
    {
        var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_GET_DB_ALL_RECORDS_COUNT, 8, 8000);
        if (!res.Success)
            return new ChipCountResult { ErrorMessage = res.ErrorMessage };

        var result = new ChipCountResult
        {
            Success = true, Response = res, VidPid = device.VidPid,
            DriverVersion = Version.TryParse(device.DriverVersion, out _) ? device.DriverVersion : T("Unknown")
        };
        _log(LogLevel.Debug, result.ReportedCount is int count ? F("DriverCount", count) : T("CountUnconfirmed"));
        return result;
    }

    public ChipCountResult EraseDatabase(BiometricDeviceInfo device)
    {
        RequireVendorDevice(device);
        return ExecuteMaintenance<ChipCountResult>(operation => ExecuteExclusive(device, operation), handle =>
        {
            var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_ERASE_DATABASE, 0, 20000);
            RequireTransport(res);
            if (!SynapticsIoctls.KnownCounter(device.VidPid, device.DriverVersion))
                return new ChipCountResult { ErrorMessage = T("CountUnconfirmed") };
            Thread.Sleep(400);
            return QueryAllRecordsCountOnHandle(handle, device);
        });
    }

    public void ResetOwnership(BiometricDeviceInfo device)
    {
        RequireVendorDevice(device);
        ExecuteMaintenance<bool>(operation => ExecuteExclusive(device, operation), handle =>
        {
            var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_RESET_OWNERSHIP, 8, 25000);
            RequireTransport(res);
            return true;
        });
    }

    // Once the driver operation starts, a transport error, timeout or failed
    // service restore cannot prove that the device was left unchanged.
    internal static T ExecuteMaintenance<T>(Func<Func<IntPtr, T>, T> exclusive, Func<IntPtr, T> command)
    {
        bool attempted = false;
        try
        {
            return exclusive(handle =>
            {
                attempted = true;
                return command(handle);
            });
        }
        catch (Exception ex) when (attempted)
        {
            throw new MaintenanceFailure(ex);
        }
    }

    private void RequireTransport(IoctlResult result)
    {
        if (!result.Success)
            throw new InvalidOperationException($"IOCTL 0x{result.IoctlCode:X8}: {result.ErrorMessage}");
        _log(LogLevel.Debug, $"IOCTL 0x{result.IoctlCode:X8}: {T("Sent")}");
    }

    private static IntPtr OpenDeviceWithRetry(string devicePath)
    {
        IntPtr h = Kernel32Native.INVALID_HANDLE_VALUE;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            h = Kernel32Native.CreateFileW(
                devicePath,
                Kernel32Native.GENERIC_READ | Kernel32Native.GENERIC_WRITE,
                Kernel32Native.FILE_SHARE_READ | Kernel32Native.FILE_SHARE_WRITE,
                IntPtr.Zero,
                Kernel32Native.OPEN_EXISTING,
                Kernel32Native.FILE_FLAG_OVERLAPPED,
                IntPtr.Zero);

            if (h != Kernel32Native.INVALID_HANDLE_VALUE)
                return h;

            int err = Marshal.GetLastWin32Error();
            if (err != Kernel32Native.ERROR_SHARING_VIOLATION || attempt == 4)
                break;

            Thread.Sleep(350);
        }
        return h;
    }

    internal unsafe interface IDeviceIo
    {
        bool Start(IntPtr device, uint code, byte* input, uint inputSize, byte* buffer, uint size, out uint bytes, ref NativeOverlapped request);
        uint Wait(IntPtr signal, uint timeout);
        void Cancel(IntPtr device, ref NativeOverlapped request);
        bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool wait);
    }

    private sealed unsafe class DeviceIo : IDeviceIo
    {
        public bool Start(IntPtr device, uint code, byte* input, uint inputSize, byte* buffer, uint size, out uint bytes, ref NativeOverlapped request)
            => Kernel32Native.DeviceIoControl(device, code, input, inputSize, buffer, size, out bytes, ref request);
        public uint Wait(IntPtr signal, uint timeout) => Kernel32Native.WaitForSingleObject(signal, timeout);
        public void Cancel(IntPtr device, ref NativeOverlapped request) => Kernel32Native.CancelIoEx(device, ref request);
        public bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool wait)
            => Kernel32Native.GetOverlappedResult(device, ref request, out bytes, wait);
    }

    internal static unsafe IoctlResult SendIoctl(IntPtr device, uint code, int size, uint timeout, IDeviceIo? io = null, byte[]? input = null)
    {
        io ??= new DeviceIo();
        var output = new byte[size];
        var signal = Kernel32Native.CreateEventW(IntPtr.Zero, true, false, null);
        if (signal == IntPtr.Zero)
            return Fail(code, Marshal.GetLastWin32Error(), "CreateEvent");

        try
        {
            var request = new NativeOverlapped { EventHandle = signal };
            fixed (byte* payload = input)
            fixed (byte* buffer = output)
            {
                if (!io.Start(device, code, payload, (uint)(input?.Length ?? 0), buffer, (uint)size, out uint bytes, ref request))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != Kernel32Native.ERROR_IO_PENDING)
                        return Fail(code, error, ExplainWin32Error(error));

                    uint wait = io.Wait(signal, timeout);
                    int waitError = wait == Kernel32Native.WAIT_TIMEOUT ? 1460 : Marshal.GetLastWin32Error();
                    if (wait != Kernel32Native.WAIT_OBJECT_0)
                        io.Cancel(device, ref request);

                    // CancelIoEx ist nur eine Anforderung. Puffer, OVERLAPPED und Ereignis
                    // bleiben bis zum Abschluss gültig, auch wenn die Abbruchanforderung scheitert.
                    if (wait != Kernel32Native.WAIT_OBJECT_0)
                    {
                        // Nach einem Wartefehler nicht erneut vom selben Ereignis abhängen.
                        while (!io.Complete(device, ref request, out bytes, false) &&
                               Marshal.GetLastWin32Error() == Kernel32Native.ERROR_IO_INCOMPLETE)
                            Thread.Sleep(10);
                        return Fail(code, waitError, T("WaitFailed"));
                    }
                    if (!io.Complete(device, ref request, out bytes, true))
                    {
                        error = Marshal.GetLastWin32Error();
                        return Fail(code, error, ExplainWin32Error(error));
                    }
                }

                if (bytes > size)
                    return Fail(code, 13, T("BadLength"));
                return new IoctlResult
                {
                    Success = true, IoctlCode = code, BytesReturned = bytes, OutputBytes = output[..(int)bytes]
                };
            }
        }
        finally
        {
            Kernel32Native.CloseHandle(signal);
        }
    }

    private static IoctlResult Fail(uint code, int err, string msg) => new()
    {
        Success = false,
        IoctlCode = code,
        Win32Error = err,
        ErrorMessage = $"{msg} (Win32 {err} / 0x{err:X})"
    };

    private static string ExplainOpenError(int err)
    {
        var text = err switch
        {
            (int)Kernel32Native.ERROR_ACCESS_DENIED => T("Denied"),
            (int)Kernel32Native.ERROR_SHARING_VIOLATION => T("InUse"),
            2 or 3 => T("Disconnected"),
            _ => T("OpenDevice")
        };
        return $"{text} (Win32 {err})";
    }

    private static string ExplainWin32Error(int err) => err switch
    {
        1 => T("Unsupported") + " (ERROR_INVALID_FUNCTION)",
        5 => T("Denied") + " (ERROR_ACCESS_DENIED)",
        21 => T("NotReady") + " (ERROR_NOT_READY)",
        31 => T("DeviceError") + " (ERROR_GEN_FAILURE)",
        87 => T("InvalidArg") + " (ERROR_INVALID_PARAMETER)",
        122 => T("Buffer") + " (ERROR_INSUFFICIENT_BUFFER)",
        1167 => T("Disconnected") + " (ERROR_DEVICE_NOT_CONNECTED)",
        _ => new System.ComponentModel.Win32Exception(err).Message
    };
}
