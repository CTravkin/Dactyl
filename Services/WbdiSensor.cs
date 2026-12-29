using BioKeyReset.Models;

namespace BioKeyReset.Services;

internal sealed record WbdiReading(string? Version = null, bool? SupportsIndicator = null, bool? Enabled = null);

// winbio_ioctl.h. Only standard WBDI requests, never vendor-specific commands.
internal sealed class WbdiSensor(IntPtr handle, Action<LogLevel, string> log, SynapticsIoctlService.IDeviceIo? io = null)
{
    internal const uint IndicatorCapability = 0x40;
    internal const uint GetIndicator = 0x00440020, SetIndicatorCode = 0x00440024;
    private const uint On = 1, Off = 2;
    // Fixed part of WINBIO_SENSOR_ATTRIBUTES, up to the variable SupportedFormat array.
    private const int AttributesSize = 28 + 3 * 256 * sizeof(char) + 8 + 4;

    private byte[]? Request(uint code, int size, byte[]? input = null)
    {
        var reply = SynapticsIoctlService.SendIoctl(handle, code, size, 4000, io, input);
        byte[] data = reply.OutputBytes;
        if (reply.Success && data.Length == 4 && code == SynapticsIoctls.IOCTL_BIOMETRIC_GET_ATTRIBUTES)
        {
            uint required = BitConverter.ToUInt32(data);
            if (required > size && required <= 65536) return Request(code, (int)required);
        }

        // A successful DeviceIoControl alone doesn't establish a successful biometric operation.
        if (reply.Success && data.Length >= 8 && BitConverter.ToUInt32(data) == data.Length &&
            BitConverter.ToInt32(data, 4) == 0 && (code == SynapticsIoctls.IOCTL_BIOMETRIC_GET_ATTRIBUTES
                ? data.Length >= AttributesSize && BitConverter.ToUInt32(data, 16) == 8
                : data.Length == size)) return data;

        string detail = !reply.Success ? reply.ErrorMessage : data.Length < 8 ? T("BadLength") :
            $"HRESULT 0x{BitConverter.ToInt32(data, 4):X8}, {data.Length} B";
        log(LogLevel.Warning, $"WBDI 0x{code:X8}: {detail}");
        return null;
    }

    private bool? ReadIndicator() => Request(GetIndicator, 12) is { } data
        ? BitConverter.ToUInt32(data, 8) switch { On => true, Off => false, _ => null }
        : null;

    internal WbdiReading Read()
    {
        var data = Request(SynapticsIoctls.IOCTL_BIOMETRIC_GET_ATTRIBUTES, 4096);
        if (data == null) return new();
        uint major = BitConverter.ToUInt32(data, 8), minor = BitConverter.ToUInt32(data, 12);
        bool indicator = (BitConverter.ToUInt32(data, 24) & IndicatorCapability) != 0;
        return new(major == 0 ? null : $"{major}.{minor}", indicator, indicator ? ReadIndicator() : null);
    }

    internal WbdiReading SetIndicator(bool enabled)
    {
        var current = Read();
        if (current.Enabled == null || current.Enabled == enabled) return current;

        // WINBIO_SET_INDICATOR -> WINBIO_BLANK_PAYLOAD. Verify the actual mode on the same handle.
        byte[] input = [8, 0, 0, 0, (byte)(enabled ? On : Off), 0, 0, 0];
        if (Request(SetIndicatorCode, 8, input) == null) return current with { Enabled = null };
        return current with { Enabled = ReadIndicator() };
    }
}
