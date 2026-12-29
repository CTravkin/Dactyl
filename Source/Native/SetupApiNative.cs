using System.Runtime.InteropServices;

namespace Dactyl.Native;

public static class SetupApiNative
{
    private const string Dll = "setupapi.dll";

    // GUID_DEVINTERFACE_BIOMETRIC_READER
    public static readonly Guid GUID_DEVINTERFACE_BIOMETRIC_READER = new("E2B5183A-99EA-4CC3-AD6B-80CA8D715B80");

    public const uint DIGCF_PRESENT = 0x00000002;
    public const uint DIGCF_ALLCLASSES = 0x00000004;
    public const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    internal const int ERROR_INVALID_DATA = 13;
    internal const int ERROR_INSUFFICIENT_BUFFER = 122;
    internal const int ERROR_NO_MORE_ITEMS = 259;
    internal const int ERROR_NOT_FOUND = 1168;
    internal const uint DEVPROP_TYPE_FILETIME = 0x10;
    internal const uint DEVPROP_TYPE_STRING = 0x12;
    internal const uint DEVPROP_TYPE_STRING_LIST = 0x2012;

    public const uint SPDRP_DEVICEDESC = 0x00000000;
    public const uint SPDRP_HARDWAREID = 0x00000001;
    public const uint SPDRP_SERVICE = 0x00000004;
    public const uint SPDRP_MFG = 0x0000000B;
    public const uint SPDRP_FRIENDLYNAME = 0x0000000C;

    public const uint SPDIT_COMPATDRIVER = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    internal static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 3
    };

    internal static readonly DEVPROPKEY DEVPKEY_Device_CompatibleIds = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 4
    };

    // DEVPKEY_Device_DriverVersion, DriverProvider, DriverInfPath, DriverDesc
    public static readonly DEVPROPKEY DEVPKEY_Device_DriverDate = new()
    {
        fmtid = new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"),
        pid = 2
    };

    public static readonly DEVPROPKEY DEVPKEY_Device_DriverVersion = new()
    {
        fmtid = new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"),
        pid = 3
    };

    public static readonly DEVPROPKEY DEVPKEY_Device_DriverProvider = new()
    {
        fmtid = new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"),
        pid = 9
    };

    public static readonly DEVPROPKEY DEVPKEY_Device_DriverInfPath = new()
    {
        fmtid = new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"),
        pid = 5
    };

    public static readonly DEVPROPKEY DEVPKEY_Device_DriverDesc = new()
    {
        fmtid = new Guid("A8B865DD-2E3D-4094-AD97-E593A70C75D6"),
        pid = 4
    };

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevsW(
        ref Guid ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport(Dll, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern IntPtr SetupDiGetClassDevsW(
        IntPtr ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport(Dll, SetLastError = true)]
    internal static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport(Dll, SetLastError = true)]
    public static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr DeviceInfoSet,
        IntPtr DeviceInfoData,
        ref Guid InterfaceClassGuid,
        uint MemberIndex,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr DeviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
        IntPtr DeviceInterfaceDetailData,
        uint DeviceInterfaceDetailDataSize,
        out uint RequiredSize,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        IntPtr DeviceInstanceId,
        uint DeviceInstanceIdSize,
        out uint RequiredSize);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        uint Property,
        out uint PropertyRegDataType,
        byte[]? PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDevicePropertyW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport(Dll, SetLastError = true)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);
}
