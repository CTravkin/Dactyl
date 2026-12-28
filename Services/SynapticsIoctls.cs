using BioKeyReset.Native;

namespace BioKeyReset.Services;

/// <summary>
/// Aus dem installierten Treiber synaWudfBioUsb123.dll / synaFpAdapter123.dll (v6.0.25.1123)
/// verifizierte IOCTL-Codes (FILE_DEVICE_BIOMETRIC = 0x44, METHOD_BUFFERED, FILE_ANY_ACCESS).
/// </summary>
public static class SynapticsIoctls
{
    public const uint FILE_DEVICE_BIOMETRIC = 0x0044;
    public const uint METHOD_BUFFERED = 0;
    public const uint FILE_ANY_ACCESS = 0;

    public static uint CtlCode(uint deviceType, uint function, uint method, uint access)
        => (deviceType << 16) | (access << 14) | (function << 2) | method;

    // Standard-WBDI
    public const uint IOCTL_BIOMETRIC_GET_ATTRIBUTES = 0x00440004; // fn=0x001 -> OnGetAttributes
    public const uint IOCTL_BIOMETRIC_RESET = 0x00440008;          // fn=0x002 -> OnReset (Out: 8 B)

    // Synaptics kensington-123 Vendor-IOCTLs
    public const uint IOCTL_SYNA_ERASE_DATABASE = 0x00442028;             // fn=0x80A -> OnEraseDatabase (In: NULL/0, Out: NULL/0)
    public const uint IOCTL_SYNA_GET_DB_ALL_RECORDS_COUNT = 0x0044202C;   // fn=0x80B -> OnGetDatabaseAllRecordsCount (In: NULL/0, Out: 8 B)
    public const uint IOCTL_SYNA_STORAGE_QUERY = 0x00442030;              // fn=0x80C -> OnStorageQuery (In: 0x50 B, Out: 0x78 B)
    public const uint IOCTL_SYNA_DELETE_FINGER = 0x00442034;              // fn=0x80D -> OnDeleteFinger (In: 0x50 B, Out: 8 B)
    public const uint IOCTL_SYNA_GET_COMMON_DATA = 0x00442038;            // fn=0x80E -> OnGetCommonData
    public const uint IOCTL_SYNA_RESET_OWNERSHIP = 0x00442040;            // fn=0x810 -> OnResetOwnership (Experten-Fallback!)

    public const int DELETE_FINGER_INPUT_SIZE = 0x50; // 76 B WINBIO_IDENTITY + 1 B SubFactor + 3 B Padding
    public const int STANDARD_RESPONSE_SIZE = 8;      // WINBIO_RESET_RESPONSE / Storage-Antwort

    /// <summary>
    /// Hardware-IDs aus synaWudfBioUsbUwpOne.inf (kensington-123).
    /// Nur für diese Geräte werden die kensington-123 Vendor-IOCTLs freigegeben.
    /// </summary>
    public static readonly string[] SupportedSyna123VidPids =
    [
        "VID_047D&PID_8054", // Kensington VeriMark IT Fingerprint Key
        "VID_06CB&PID_00D6"  // Synaptics OEM-Variante (identische INF)
    ];

    public static bool IsSyna123Supported(string instanceOrHardwareId)
    {
        if (string.IsNullOrWhiteSpace(instanceOrHardwareId))
            return false;
        var parts = instanceOrHardwareId.Split('\\');
        return parts.Length >= 2 && parts[0].Equals("USB", StringComparison.OrdinalIgnoreCase) &&
            SupportedSyna123VidPids.Any(id => parts[1].Equals(id, StringComparison.OrdinalIgnoreCase) ||
                parts[1].StartsWith(id + "&", StringComparison.OrdinalIgnoreCase));
    }

    public static string ClassifyModel(string instanceOrHardwareId, out bool supports123, out string note)
    {
        supports123 = false;
        if (IsSyna123Supported(instanceOrHardwareId) && instanceOrHardwareId.Contains("VID_047D&PID_8054", StringComparison.OrdinalIgnoreCase))
        {
            supports123 = true;
            note = T("VendorNotice");
            return "Kensington VeriMark IT Fingerprint Key";
        }
        if (IsSyna123Supported(instanceOrHardwareId) && instanceOrHardwareId.Contains("VID_06CB&PID_00D6", StringComparison.OrdinalIgnoreCase))
        {
            supports123 = true;
            note = T("VendorNotice");
            return "Synaptics VeriMark IT (OEM)";
        }
        if (instanceOrHardwareId.Contains("VID_047D&PID_00F2", StringComparison.OrdinalIgnoreCase) ||
            instanceOrHardwareId.Contains("VID_06CB&PID_00DE", StringComparison.OrdinalIgnoreCase))
        {
            note = T("WinBioOnly");
            return "Kensington VeriMark DT Fingerprint Key";
        }
        if (instanceOrHardwareId.Contains("VID_06CB&PID_0088", StringComparison.OrdinalIgnoreCase))
        {
            note = T("WinBioOnly");
            return "Kensington VeriMark Fingerprint Key";
        }

        note = T("WinBioOnly");
        return T("UnknownReader");
    }

    /// <summary>
    /// Baut den exakt 80 Byte (0x50) großen Eingabepuffer für OnDeleteFinger (0x00442034).
    /// Layout aus synaFpAdapter123.dll @ 0xae90..0xaf3a:
    /// [0x00..0x4B] WINBIO_IDENTITY (76 Bytes)
    /// [0x4C]       SubFactor (1 Byte)
    /// [0x4D..0x4F] Padding (3 Bytes, 0x00)
    /// </summary>
    public static byte[] BuildDeleteFingerInput(WinBioNative.WINBIO_IDENTITY identity, byte subFactor)
    {
        byte[] idBytes = identity.ToBytes();
        if (idBytes.Length != 76)
            throw new InvalidOperationException($"WINBIO_IDENTITY: {idBytes.Length} B ≠ 76 B");

        byte[] payload = new byte[DELETE_FINGER_INPUT_SIZE];
        Buffer.BlockCopy(idBytes, 0, payload, 0, 76);
        payload[0x4C] = subFactor;
        return payload;
    }

    // Für die herstellerspezifische Antwort liegt kein bestätigtes Zählerformat vor.
    // Weder die Position des Zählers noch die Bedeutung von 0 sind durch WBDI festgelegt.
    // On VeriMark IT with 6.0.20.1123, adding and removing one enrollment
    // changed the two little-endian words from (4,0) to (5,0) and back.
    // Neither an all-zero response nor the erase result was validated.
    internal static int? ReportedCount(string vidPid, string version, byte[] bytes, uint length)
    {
        if (vidPid != "VID_047D&PID_8054" || version != "6.0.20.1123" ||
            length != STANDARD_RESPONSE_SIZE || bytes.Length != length || BitConverter.ToUInt32(bytes, 4) != 0)
            return null;
        int count = BitConverter.ToInt32(bytes);
        return count is >= 1 and <= 10 ? count : null;
    }

    public static string DescribeCountResponse(byte[] bytes, uint length, string driverVersion)
    {
        if (length != STANDARD_RESPONSE_SIZE || bytes.Length != length)
            return $"{T("BadLength")} ({length} B)";
        for (int offset = 0; offset < STANDARD_RESPONSE_SIZE; offset += 4)
        {
            int value = BitConverter.ToInt32(bytes, offset);
            if (value < 0)
                return $"{F("PossibleError", offset)}: {WinBioNative.FormatHResult(value)}";
        }
        return F("UnknownFormat", driverVersion);
    }

    public static string? ResetError(byte[] bytes, uint length)
    {
        // WINBIO_BLANK_PAYLOAD: DWORD PayloadSize, HRESULT WinBioHresult
        if (length != STANDARD_RESPONSE_SIZE || bytes.Length != length || BitConverter.ToUInt32(bytes) != length)
            return T("BadReset");
        int hr = BitConverter.ToInt32(bytes, 4);
        return hr == WinBioNative.S_OK ? null : WinBioNative.FormatHResult(hr);
    }
}
