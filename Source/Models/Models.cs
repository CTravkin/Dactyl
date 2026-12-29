namespace Dactyl.Models;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
    Debug,
    Hex
}

public sealed class LogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; } = string.Empty;

    public string LevelTag => Level switch
    {
        LogLevel.Info => "INFO",
        LogLevel.Success => "OK",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Debug => "DEBUG",
        LogLevel.Hex => "HEX",
        _ => "INFO"
    };

    public string Formatted => $"[{Timestamp:HH:mm:ss.fff}] [{LevelTag}] {Message}";
}

public sealed class BiometricDeviceInfo
{
    public string DisplayName { get; init; } = T("UnknownReader");
    internal string? SelectionLabel { get; set; }
    public string DevicePath { get; init; } = string.Empty;
    public string InstanceId { get; init; } = string.Empty;
    public string[] HardwareIds { get; init; } = [];
    public string[] CompatibleIds { get; init; } = [];
    public string InstanceLabel
    {
        get
        {
            var parts = InstanceId.Split('\\');
            return parts.Length == 3 && parts[2].Length > 0 && !string.IsNullOrEmpty(VidPid) &&
                parts[1].Contains(VidPid, StringComparison.OrdinalIgnoreCase) ? parts[2] : InstanceId;
        }
    }
    public string VidPid { get; init; } = string.Empty;
    public string DeviceId => VidPid is "" or "—"
        ? HardwareIds.FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) ?? "—" : VidPid;
    public string Manufacturer { get; init; } = "—";
    public string DriverProvider { get; init; } = "—";
    public string DriverVersion { get; init; } = "—";
    public DateTime? DriverDate { get; init; }
    public string DriverLabel => DriverDate is { } date ? $"{DriverVersion}, {date:d}" : DriverVersion;
    public string DriverInf { get; init; } = "—";
    public uint? WinBioUnitId { get; set; }
    public string FirmwareVersion { get; set; } = "—";
    public bool SupportsSyna123Ioctls { get; init; }
    public string CompatibilityNote { get; init; } = string.Empty;
    public string DiagnosticSummary
    {
        get
        {
            using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
            string Safe(string value) => Services.Journal.Field(value, user.Name, this);
            return $"{Safe(ModelFamily)} ({Safe(VidPid)}), {T("Driver")} {Safe(DriverVersion)} ({Safe(DriverInf)})";
        }
    }
    public string ModelFamily { get; init; } = T("UnknownReader");
}

public sealed class EnrolledFingerItem
{
    public uint UnitId { get; init; }
    public byte SubFactor { get; init; }
    public string Code => $"{T("WinBioCode")} 0x{SubFactor:X2}";
    public string FingerName => Native.WinBioNative.GetSubFactorName(SubFactor);
    public string AccountSid { get; init; } = string.Empty;
    public bool IsCurrentUser { get; init; }
    public string Source { get; init; } = "Windows Hello";
}

internal sealed record IdentificationResult(uint? Unit = null, byte Slot = 0, int Status = 0, uint RejectDetail = 0)
{
    public bool Matched => Unit.HasValue && Status == 0;
    // Identify reports UNKNOWN_ID for an unmatched sample. A filtered success has no unit.
    public bool IsNoMatch => Status is Native.WinBioNative.WINBIO_E_UNKNOWN_ID or Native.WinBioNative.WINBIO_E_NO_MATCH ||
        (Status == 0 && !Unit.HasValue);
    public string Message => Matched ? F("Match", Native.WinBioNative.GetSubFactorName(Slot)) :
        IsNoMatch ? T("NoMatch") :
        Status == Native.WinBioNative.WINBIO_E_BAD_CAPTURE ? T("BadCapture") : T("ScanError");
}

public sealed class IoctlResult
{
    public bool Success { get; init; }
    public uint IoctlCode { get; init; }
    public int Win32Error { get; init; }
    public uint BytesReturned { get; init; }
    public byte[] OutputBytes { get; init; } = Array.Empty<byte>();
    public string ErrorMessage { get; init; } = string.Empty;

    public string OutputHex => OutputBytes.Length == 0
        ? T("Empty")
        : BitConverter.ToString(OutputBytes).Replace("-", " ");
}

public sealed class ChipCountResult
{
    public bool Success { get; init; }
    public string VidPid { get; init; } = string.Empty;
    public int? ReportedCount => Success && Response is { Success: true } ?
        Services.SynapticsIoctls.ReportedCount(VidPid, DriverVersion, Response.OutputBytes, Response.BytesReturned) : null;
    public IoctlResult? Response { get; init; }
    public string DriverVersion { get; init; } = string.Empty;
    public string RawHex => Response?.OutputHex ?? string.Empty;
    public string Summary => ReportedCount is int count ? F("DriverCount", count) : Response == null ? string.Empty :
        Services.SynapticsIoctls.DescribeCountResponse(Response.OutputBytes, Response.BytesReturned, DriverVersion);
    public string ErrorMessage { get; init; } = string.Empty;
}

public sealed class DatabaseRecordInfo
{
    public Guid DatabaseId { get; init; }
    public uint Attributes { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public bool FileExists { get; init; }
}
