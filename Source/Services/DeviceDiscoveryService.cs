using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Dactyl.Models;
using Dactyl.Native;

namespace Dactyl.Services;

internal sealed class ReaderChangedFailure() : InvalidOperationException(T("ReaderChanged"));

public sealed class DeviceDiscoveryService
{
    private static readonly Regex VidPidRegex = new(@"(?:^|&)(VID_[0-9A-F]{4}&PID_[0-9A-F]{4})(?:&|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Encoding StrictUnicode = new UnicodeEncoding(false, false, true);

    internal static bool SameReader(BiometricDeviceInfo expected, BiometricDeviceInfo current) =>
        !string.IsNullOrWhiteSpace(expected.InstanceId) && !string.IsNullOrWhiteSpace(expected.DevicePath) &&
        expected.InstanceId.Equals(current.InstanceId, StringComparison.OrdinalIgnoreCase) &&
        expected.DevicePath.Equals(current.DevicePath, StringComparison.OrdinalIgnoreCase) &&
        expected.DriverVersion == current.DriverVersion && expected.DriverInf == current.DriverInf;

    internal static void RequirePresent(BiometricDeviceInfo expected) => FindPresent(expected);

    internal static void RequireDriverReaderPresent(BiometricDeviceInfo expected)
    {
        var current = FindPresent(expected);
        if (!SameDriverIds(expected, current))
            throw new ReaderChangedFailure();
    }

    internal static bool SameDriverIds(BiometricDeviceInfo expected, BiometricDeviceInfo current) =>
        expected.DriverDate == current.DriverDate &&
        new HashSet<string>(expected.HardwareIds, StringComparer.OrdinalIgnoreCase).SetEquals(current.HardwareIds) &&
        new HashSet<string>(expected.CompatibleIds, StringComparer.OrdinalIgnoreCase).SetEquals(current.CompatibleIds);

    private static BiometricDeviceInfo FindPresent(BiometricDeviceInfo expected)
    {
        var matches = new DeviceDiscoveryService().EnumerateReaders().Where(d => SameReader(expected, d)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw new ReaderChangedFailure();
    }

    // WUA installs a package for the computer. Another present devnode can
    // match the same ID even if it does not expose the biometric interface.
    internal static HashSet<string> OtherPresentDeviceIds(BiometricDeviceInfo expected)
    {
        var set = SetupApiNative.SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero,
            SetupApiNative.DIGCF_PRESENT | SetupApiNative.DIGCF_ALLCLASSES);
        RequireDeviceInfoSet(set);
        try
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (uint index = 0; ; index++)
            {
                var data = NewDeviceInfoData();
                if (!SetupApiNative.SetupDiEnumDeviceInfo(set, index, ref data))
                {
                    RequireEnumerationEnd(nameof(SetupApiNative.SetupDiEnumDeviceInfo), Marshal.GetLastPInvokeError());
                    return result;
                }
                if (string.Equals(GetInstanceId(set, ref data), expected.InstanceId, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.UnionWith(GetDeviceIds(set, ref data, SetupApiNative.DEVPKEY_Device_HardwareIds));
                result.UnionWith(GetDeviceIds(set, ref data, SetupApiNative.DEVPKEY_Device_CompatibleIds));
            }
        }
        finally { SetupApiNative.SetupDiDestroyDeviceInfoList(set); }
    }

    public List<BiometricDeviceInfo> EnumerateReaders()
    {
        var result = new List<BiometricDeviceInfo>();
        Guid guid = SetupApiNative.GUID_DEVINTERFACE_BIOMETRIC_READER;

        IntPtr hDevInfo = SetupApiNative.SetupDiGetClassDevsW(
            ref guid,
            null,
            IntPtr.Zero,
            SetupApiNative.DIGCF_PRESENT | SetupApiNative.DIGCF_DEVICEINTERFACE);

        RequireDeviceInfoSet(hDevInfo);

        try
        {
            uint index = 0;
            while (true)
            {
                var ifData = new SetupApiNative.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVICE_INTERFACE_DATA>()
                };

                if (!SetupApiNative.SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, index, ref ifData))
                {
                    RequireEnumerationEnd(nameof(SetupApiNative.SetupDiEnumDeviceInterfaces), Marshal.GetLastPInvokeError());
                    break;
                }

                index++;

                var devInfoData = NewDeviceInfoData();
                const int pathOffset = sizeof(uint);
                const string detail = nameof(SetupApiNative.SetupDiGetDeviceInterfaceDetailW);
                bool sized = SetupApiNative.SetupDiGetDeviceInterfaceDetailW(
                    hDevInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, ref devInfoData);
                RequireBufferSize(detail, sized, Marshal.GetLastPInvokeError(), reqSize, pathOffset + sizeof(char));

                IntPtr detailBuf = Marshal.AllocHGlobal(checked((int)reqSize));
                try
                {
                    // cbSize is the fixed structure size. DevicePath starts after its DWORD field.
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);

                    if (!SetupApiNative.SetupDiGetDeviceInterfaceDetailW(
                        hDevInfo, ref ifData, detailBuf, reqSize, out uint bytes, ref devInfoData))
                        throw NativeError(detail, Marshal.GetLastPInvokeError());
                    if (bytes > reqSize || bytes < pathOffset + sizeof(char) || (bytes - pathOffset) % sizeof(char) != 0)
                        throw NativeError(detail, SetupApiNative.ERROR_INVALID_DATA);

                    string devicePath = ReadNativeString(IntPtr.Add(detailBuf, pathOffset), (bytes - pathOffset) / sizeof(char), detail);
                    string instanceId = GetInstanceId(hDevInfo, ref devInfoData);
                    var hardwareIds = GetDeviceIds(hDevInfo, ref devInfoData, SetupApiNative.DEVPKEY_Device_HardwareIds);
                    var compatibleIds = GetDeviceIds(hDevInfo, ref devInfoData, SetupApiNative.DEVPKEY_Device_CompatibleIds);
                    string friendly = GetRegistryPropertyString(hDevInfo, ref devInfoData, SetupApiNative.SPDRP_FRIENDLYNAME);
                    string desc = GetRegistryPropertyString(hDevInfo, ref devInfoData, SetupApiNative.SPDRP_DEVICEDESC);
                    string mfg = GetRegistryPropertyString(hDevInfo, ref devInfoData, SetupApiNative.SPDRP_MFG);

                    string drvVer = GetDevicePropertyString(hDevInfo, ref devInfoData, SetupApiNative.DEVPKEY_Device_DriverVersion);
                    string drvProv = OptionalProperty(() => GetDevicePropertyString(hDevInfo, ref devInfoData,
                        SetupApiNative.DEVPKEY_Device_DriverProvider), "");
                    string drvInf = GetDevicePropertyString(hDevInfo, ref devInfoData, SetupApiNative.DEVPKEY_Device_DriverInfPath);
                    string drvDesc = OptionalProperty(() => GetDevicePropertyString(hDevInfo, ref devInfoData,
                        SetupApiNative.DEVPKEY_Device_DriverDesc), "");

                    string modelFamily = SynapticsIoctls.ClassifyModel(instanceId, out bool supports123, out string note);
                    string vidPid = GetVidPid(instanceId);

                    string display = FirstNonEmpty(friendly, drvDesc, desc, modelFamily);

                    result.Add(new BiometricDeviceInfo
                    {
                        DisplayName = display,
                        DevicePath = devicePath,
                        InstanceId = instanceId,
                        HardwareIds = hardwareIds,
                        CompatibleIds = compatibleIds,
                        VidPid = vidPid,
                        Manufacturer = FirstNonEmpty(mfg, drvProv, "—"),
                        DriverProvider = FirstNonEmpty(drvProv, "—"),
                        DriverDate = OptionalProperty(() => GetDriverDate(hDevInfo, ref devInfoData), null),
                        DriverVersion = FirstNonEmpty(drvVer, "—"),
                        DriverInf = FirstNonEmpty(drvInf, "—"),
                        SupportsSyna123Ioctls = supports123,
                        CompatibilityNote = note,
                        ModelFamily = modelFamily
                    });
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupApiNative.SetupDiDestroyDeviceInfoList(hDevInfo);
        }

        // VeriMark IT / unterstützte Geräte zuerst sortieren
        return result
            .OrderByDescending(d => d.SupportsSyna123Ioctls)
            .ThenBy(d => d.DisplayName)
            .ThenBy(d => d.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Missing presentation fields must not invalidate another reader's identity.
    // Identity, driver version, INF and hardware ID errors still fail closed.
    internal static T OptionalProperty<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex) when (ex is Win32Exception or DecoderFallbackException) { return fallback; }
    }

    internal static string GetVidPid(string instanceId)
    {
        var parts = instanceId.Split('\\');
        var match = parts.Length == 3 ? VidPidRegex.Match(parts[1]) : Match.Empty;
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : "—";
    }

    private static SetupApiNative.SP_DEVINFO_DATA NewDeviceInfoData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVINFO_DATA>()
    };

    private static Win32Exception NativeError(string operation, int error) => new(error, $"{operation} (0x{error:X8})");

    private static void RequireDeviceInfoSet(IntPtr set)
    {
        if (set == Kernel32Native.INVALID_HANDLE_VALUE || set == IntPtr.Zero)
            throw NativeError(nameof(SetupApiNative.SetupDiGetClassDevsW), Marshal.GetLastPInvokeError());
    }

    internal static void RequireEnumerationEnd(string operation, int error)
    {
        if (error != SetupApiNative.ERROR_NO_MORE_ITEMS) throw NativeError(operation, error);
    }

    private static void RequireBufferSize(string operation, bool succeeded, int error, uint size, uint minimum)
    {
        if (!succeeded && error != SetupApiNative.ERROR_INSUFFICIENT_BUFFER) throw NativeError(operation, error);
        if (size < minimum) throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
    }

    private static string ReadNativeString(IntPtr buffer, uint characters, string operation)
    {
        string value = Marshal.PtrToStringUni(buffer, checked((int)characters));
        int terminator = value.IndexOf('\0');
        if (terminator <= 0) throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
        return value[..terminator];
    }

    private static string GetInstanceId(IntPtr hDevInfo, ref SetupApiNative.SP_DEVINFO_DATA devInfoData)
    {
        const string operation = nameof(SetupApiNative.SetupDiGetDeviceInstanceIdW);
        bool sized = SetupApiNative.SetupDiGetDeviceInstanceIdW(hDevInfo, ref devInfoData, IntPtr.Zero, 0, out uint reqChars);
        RequireBufferSize(operation, sized, Marshal.GetLastPInvokeError(), reqChars, 2);

        IntPtr buf = Marshal.AllocHGlobal(checked((int)reqChars * sizeof(char)));
        try
        {
            if (!SetupApiNative.SetupDiGetDeviceInstanceIdW(hDevInfo, ref devInfoData, buf, reqChars, out uint chars))
                throw NativeError(operation, Marshal.GetLastPInvokeError());
            if (chars > reqChars || chars < 2) throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
            return ReadNativeString(buf, chars, operation);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static string[] GetDeviceIds(IntPtr set, ref SetupApiNative.SP_DEVINFO_DATA data, SetupApiNative.DEVPROPKEY key)
    {
        var buffer = GetDeviceProperty(set, ref data, key, SetupApiNative.DEVPROP_TYPE_STRING_LIST);
        return buffer is null ? [] : ParseDeviceIds(buffer);
    }

    internal static string[] ParseDeviceIds(ReadOnlySpan<byte> buffer)
    {
        const string operation = nameof(SetupApiNative.SetupDiGetDevicePropertyW);
        string text;
        try { text = StrictUnicode.GetString(buffer); }
        catch (DecoderFallbackException) { throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA); }
        // An empty MULTI_SZ is represented by a list terminator only.
        if (text is "\0" or "\0\0") return [];
        if (!text.EndsWith("\0\0", StringComparison.Ordinal))
            throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
        string[] ids = text[..^2].Split('\0');
        if (ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl)))
            throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
        return ids;
    }

    private static string GetRegistryPropertyString(IntPtr hDevInfo, ref SetupApiNative.SP_DEVINFO_DATA devInfoData, uint property) =>
        GetRegistryPropertyValues(hDevInfo, ref devInfoData, property).FirstOrDefault() ?? string.Empty;

    private static string[] GetRegistryPropertyValues(IntPtr hDevInfo, ref SetupApiNative.SP_DEVINFO_DATA devInfoData, uint property)
    {
        SetupApiNative.SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devInfoData, property, out _, null, 0, out uint reqSize);
        if (reqSize == 0)
            return [];

        byte[] buf = new byte[reqSize];
        if (!SetupApiNative.SetupDiGetDeviceRegistryPropertyW(hDevInfo, ref devInfoData, property, out _, buf, reqSize, out _))
            return [];

        return Encoding.Unicode.GetString(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static DateTime? GetDriverDate(IntPtr set, ref SetupApiNative.SP_DEVINFO_DATA data)
    {
        var buffer = GetDeviceProperty(set, ref data, SetupApiNative.DEVPKEY_Device_DriverDate, SetupApiNative.DEVPROP_TYPE_FILETIME);
        if (buffer is null) return null;
        if (buffer.Length != sizeof(long))
            throw NativeError(nameof(SetupApiNative.SetupDiGetDevicePropertyW), SetupApiNative.ERROR_INVALID_DATA);
        long value = BitConverter.ToInt64(buffer);
        if (value <= 0) return null;
        try { return DateTime.FromFileTimeUtc(value).Date; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string GetDevicePropertyString(IntPtr hDevInfo, ref SetupApiNative.SP_DEVINFO_DATA devInfoData, SetupApiNative.DEVPROPKEY key)
    {
        var buffer = GetDeviceProperty(hDevInfo, ref devInfoData, key, SetupApiNative.DEVPROP_TYPE_STRING);
        return buffer is null ? string.Empty : StrictUnicode.GetString(buffer).TrimEnd('\0');
    }

    private static byte[]? GetDeviceProperty(IntPtr set, ref SetupApiNative.SP_DEVINFO_DATA data,
        SetupApiNative.DEVPROPKEY key, uint expectedType)
    {
        const string operation = nameof(SetupApiNative.SetupDiGetDevicePropertyW);
        bool sized = SetupApiNative.SetupDiGetDevicePropertyW(set, ref data, ref key, out _, null, 0, out uint required, 0);
        int error = Marshal.GetLastPInvokeError();
        if (!sized && error == SetupApiNative.ERROR_NOT_FOUND) return null;
        RequireBufferSize(operation, sized, error, required, 1);

        var buffer = new byte[checked((int)required)];
        if (!SetupApiNative.SetupDiGetDevicePropertyW(set, ref data, ref key, out uint type, buffer, required, out uint size, 0))
            throw NativeError(operation, Marshal.GetLastPInvokeError());
        if (type != expectedType || size == 0 || size > required)
            throw NativeError(operation, SetupApiNative.ERROR_INVALID_DATA);
        return size == required ? buffer : buffer[..(int)size];
    }

    private static string FirstNonEmpty(params string[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
}
