using System.Runtime.InteropServices;
using BioKeyReset.Models;
using BioKeyReset.Native;

namespace BioKeyReset.Services;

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
            throw new InvalidOperationException("Gerätepfad oder Gerätekennung fehlt.");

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
        });
    }

    private static void RequireVendorDevice(BiometricDeviceInfo device)
    {
        if (!device.SupportsSyna123Ioctls || !SynapticsIoctls.IsSyna123Supported(device.InstanceId))
            throw new InvalidOperationException("Kein unterstütztes kensington-123-Gerät.");
    }

    public ChipCountResult GetAllRecordsCount(BiometricDeviceInfo device)
    {
        RequireVendorDevice(device);
        return ExecuteExclusive(device, handle => QueryAllRecordsCountOnHandle(handle, device.DriverVersion));
    }

    private ChipCountResult QueryAllRecordsCountOnHandle(IntPtr handle, string driverVersion)
    {
        var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_GET_DB_ALL_RECORDS_COUNT, 8, 8000);
        if (!res.Success)
            return new ChipCountResult { ErrorMessage = res.ErrorMessage };

        string summary = SynapticsIoctls.DescribeCountResponse(res.OutputBytes, res.BytesReturned, driverVersion);
        _log(LogLevel.Debug, $"OnGetDatabaseAllRecordsCount ({res.BytesReturned} B): {res.OutputHex} – {summary}");
        return new ChipCountResult { Success = true, RawHex = res.OutputHex, Summary = summary };
    }

    public void SoftResetSensor(BiometricDeviceInfo device)
    {
        ExecuteExclusive(device, handle =>
        {
            var res = SendIoctl(handle, SynapticsIoctls.IOCTL_BIOMETRIC_RESET, 8, 15000);
            RequireTransport(res);
            if (SynapticsIoctls.ResetError(res.OutputBytes, res.BytesReturned) is string error)
                throw new InvalidOperationException(error);
            return true;
        });
    }

    public ChipCountResult EraseDatabase(BiometricDeviceInfo device)
    {
        RequireVendorDevice(device);
        return ExecuteExclusive(device, handle =>
        {
            var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_ERASE_DATABASE, 0, 20000);
            RequireTransport(res);
            Thread.Sleep(400);
            return QueryAllRecordsCountOnHandle(handle, device.DriverVersion);
        });
    }

    public void ResetOwnership(BiometricDeviceInfo device)
    {
        RequireVendorDevice(device);
        ExecuteExclusive(device, handle =>
        {
            var res = SendIoctl(handle, SynapticsIoctls.IOCTL_SYNA_RESET_OWNERSHIP, 8, 25000);
            RequireTransport(res);
            return true;
        });
    }

    private void RequireTransport(IoctlResult result)
    {
        if (!result.Success)
            throw new InvalidOperationException($"IOCTL 0x{result.IoctlCode:X8}: {result.ErrorMessage}");
        _log(LogLevel.Debug, $"IOCTL 0x{result.IoctlCode:X8} übertragen. Antwort: {result.OutputHex}");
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
        bool Start(IntPtr device, uint code, byte* buffer, uint size, out uint bytes, ref NativeOverlapped request);
        uint Wait(IntPtr signal, uint timeout);
        void Cancel(IntPtr device, ref NativeOverlapped request);
        bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool wait);
    }

    private sealed unsafe class DeviceIo : IDeviceIo
    {
        public bool Start(IntPtr device, uint code, byte* buffer, uint size, out uint bytes, ref NativeOverlapped request)
            => Kernel32Native.DeviceIoControl(device, code, null, 0, buffer, size, out bytes, ref request);
        public uint Wait(IntPtr signal, uint timeout) => Kernel32Native.WaitForSingleObject(signal, timeout);
        public void Cancel(IntPtr device, ref NativeOverlapped request) => Kernel32Native.CancelIoEx(device, ref request);
        public bool Complete(IntPtr device, ref NativeOverlapped request, out uint bytes, bool wait)
            => Kernel32Native.GetOverlappedResult(device, ref request, out bytes, wait);
    }

    internal static unsafe IoctlResult SendIoctl(IntPtr device, uint code, int size, uint timeout, IDeviceIo? io = null)
    {
        io ??= new DeviceIo();
        var output = new byte[size];
        var signal = Kernel32Native.CreateEventW(IntPtr.Zero, true, false, null);
        if (signal == IntPtr.Zero)
            return Fail(code, Marshal.GetLastWin32Error(), "CreateEvent fehlgeschlagen.");

        try
        {
            var request = new NativeOverlapped { EventHandle = signal };
            fixed (byte* buffer = output)
            {
                if (!io.Start(device, code, buffer, (uint)size, out uint bytes, ref request))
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
                        return Fail(code, waitError, "Warten fehlgeschlagen. Ergebnis nicht bestätigt.");
                    }
                    if (!io.Complete(device, ref request, out bytes, true))
                    {
                        error = Marshal.GetLastWin32Error();
                        return Fail(code, error, ExplainWin32Error(error));
                    }
                }

                if (bytes > size)
                    return Fail(code, 13, "Ungültige Antwortlänge.");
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

    private static string ExplainOpenError(int err) => err switch
    {
        (int)Kernel32Native.ERROR_ACCESS_DENIED =>
            "Zugriff verweigert beim Öffnen des Sticks (Win32 5). Bitte die App als Administrator starten.",
        (int)Kernel32Native.ERROR_SHARING_VIOLATION =>
            "Der Stick ist noch exklusiv belegt (Win32 32). Schließe die Windows-Einstellungen oder andere Biometrie-Apps und versuche es erneut.",
        2 or 3 =>
            $"Gerätepfad nicht gefunden (Win32 {err}). Prüfe, ob der USB-Stick fest steckt.",
        _ =>
            $"Gerät konnte nicht geöffnet werden (Win32 {err})."
    };

    private static string ExplainWin32Error(int err) => err switch
    {
        1 => "Funktion vom Treiber nicht unterstützt (ERROR_INVALID_FUNCTION).",
        5 => "Zugriff verweigert (ERROR_ACCESS_DENIED).",
        21 => "Gerät ist nicht bereit (ERROR_NOT_READY).",
        31 => "Ein am System angeschlossenes Gerät funktioniert nicht (ERROR_GEN_FAILURE).",
        87 => "Ungültiger Parameter (ERROR_INVALID_PARAMETER).",
        122 => "Ausgabepuffer zu klein (ERROR_INSUFFICIENT_BUFFER).",
        1167 => "Gerät ist nicht angeschlossen (ERROR_DEVICE_NOT_CONNECTED).",
        _ => new System.ComponentModel.Win32Exception(err).Message
    };
}
