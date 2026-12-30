using System.Diagnostics;
using System.Text.RegularExpressions;
using Dactyl.Models;

namespace Dactyl.Services;

internal static class Journal
{
    internal static string Timed(string message, long start) =>
        $"{message} ({F("LogElapsed", (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds)})";

    internal static string HelloCount(int count)
    {
        string key = count == 1 ? "HelloCountOne" : "HelloCount";
        if (LanguageCode == "ru" && count % 100 is not (>= 11 and <= 14))
            key = (count % 10) switch { 1 => "HelloCountOne", 2 or 3 or 4 => "HelloCountFew", _ => "HelloCount" };
        return F(key, count);
    }

    internal static string Samples(EnrollmentGuide guide)
    {
        string total = guide.Total > 0 ? guide.Total.ToString() : "—";
        if (guide is { Center: 0, Top: 0, Bottom: 0, Left: 0, Right: 0 }) return total;
        return $"{total} ({F("LogZones", guide.Center, guide.Top, guide.Bottom, guide.Left, guide.Right)})";
    }

    // Exception messages may contain account names, paths or PnP instance IDs.
    // Keep the native operation and codes, never arbitrary exception text.
    internal static string Error(Exception ex)
    {
        if (ex is ReaderChangedFailure) return T("ReaderChanged");
        if (ex is MaintenanceBusyFailure) return T("MaintenanceBusy");
        if (ex is WinBioFailure or EnrollmentFailure) return ex.Message;
        if (ex is System.ComponentModel.Win32Exception win32) return $"Win32 {win32.NativeErrorCode}";
        string[] reasons = ["RestoreFailed", "ServiceBusy", "ServiceChanged", "SensorFailed", "SensorTimeout",
            "Denied", "InUse", "NotReady", "ReaderChanged", "Disconnected", "StartTimeout", "StopTimeout",
            "OpenDevice", "NoPath", "ITOnly", "Unsupported", "SensorReboot"];
        var details = reasons.Select(T).Where(reason => ex.Message.Contains(reason, StringComparison.Ordinal))
            .Concat(Regex.Matches(ex.Message, @"\b(?:Win32 \d{1,10}|PnPUtil \(\d{1,10}\)|0x[0-9A-Fa-f]{8})\b")
                .Select(m => m.Value)).Distinct().ToArray();
        return details.Length > 0 ? string.Join(", ", details) : $"{ex.GetType().Name} (0x{ex.HResult:X8})";
    }

    internal static string Field(string value, string account, BiometricDeviceInfo device)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(['\\', '/', '\r', '\n', '#']) >= 0 ||
            value.Contains("S-1-", StringComparison.OrdinalIgnoreCase)) return "—";
        var user = account.Split('\\')[^1];
        var serial = device.InstanceId.Split('\\')[^1];
        if (user.Length > 0 && value.Contains(user, StringComparison.OrdinalIgnoreCase) ||
            serial.Length > 0 && value.Contains(serial, StringComparison.OrdinalIgnoreCase)) return "—";
        return value;
    }
}
