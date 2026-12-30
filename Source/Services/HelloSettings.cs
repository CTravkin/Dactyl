using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Dactyl.Services;

internal readonly record struct HelloSetting(string? Key, bool Managed = false)
{
    public string Value => Key == null ? "—" : T(Key);
    public string Hint(string key) => Key == null ? T("Unavailable") :
        T(key) + (Managed ? Environment.NewLine + T("Managed") : "");
}

internal sealed record HelloSettings(string Build, string Windows, HelloSetting Biometrics,
    HelloSetting Logon, HelloSetting Ess, string? Startup = null, bool? EssCapable = null)
{
    private const string Core = "ext-ms-win-biometrics-winbio-core-l1.dll";

    [DllImport("winbio.dll", ExactSpelling = true)]
    private static extern void WinBioGetEnabledSetting(out byte enabled, out uint source);
    [DllImport("winbio.dll", ExactSpelling = true)]
    private static extern void WinBioGetLogonSetting(out byte enabled, out uint source);
    [DllImport(Core, ExactSpelling = true)]
    private static extern int WinBioIsDeviceEnhancedSignInSecurityCapable(out int capable);
    [DllImport(Core, ExactSpelling = true)]
    private static extern int WinBioIsDeviceEnhancedSignInSecurityEnabled(out int enabled);
    [DllImport(Core, ExactSpelling = true)]
    private static extern int WinBioGetEnhancedSignInSecurityStateSource(out uint source);

    // WINBIO_SETTING_SOURCE_POLICY = 2, WINBIO_POLICY_ADMIN = 3 (different enums).
    internal static HelloSetting Policy(byte value, uint source, bool logon) =>
        source is < 1 or > 3 ? default : new(logon ? (value != 0 ? "Allowed" : "Forbidden")
            : (value != 0 ? "Enabled" : "Disabled"), source == 2);

    private static HelloSetting ReadPolicy(bool logon)
    {
        try
        {
            byte value;
            uint source;
            if (logon) WinBioGetLogonSetting(out value, out source);
            else WinBioGetEnabledSetting(out value, out source);
            return Policy(value, source, logon);
        }
        catch (EntryPointNotFoundException) { return default; }
        catch (DllNotFoundException) { return default; }
    }

    private static HelloSetting ReadEss(out bool? supported)
    {
        supported = null;
        try
        {
            if (WinBioIsDeviceEnhancedSignInSecurityCapable(out int capable) != 0) return default;
            supported = capable != 0;
            if (capable == 0) return new("EssUnsupported");
            if (WinBioIsDeviceEnhancedSignInSecurityEnabled(out int enabled) != 0) return default;
            bool managed = false;
            try { managed = WinBioGetEnhancedSignInSecurityStateSource(out uint source) == 0 && source == 3; }
            catch (EntryPointNotFoundException) { }
            return new(enabled != 0 ? "Enabled" : "Disabled", managed);
        }
        catch (EntryPointNotFoundException) { return default; }
        catch (DllNotFoundException) { return default; }
    }

    internal static HelloSettings Read(bool queryWinBio)
    {
        var version = Environment.OSVersion.Version;
        string build = version.Build.ToString();
        string windows = version.Build >= 22000 ? "Windows 11" : "Windows 10";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("UBR") is int revision) build += "." + revision;
            var edition = key?.GetValue("EditionID") as string;
            windows += edition switch
            {
                "Professional" => " Pro", "Core" => " Home",
                "Enterprise" or "Education" => " " + edition, _ => ""
            };
            if (key?.GetValue("InstallationType") is string type && type != "Client" &&
                key.GetValue("ProductName") is string product) windows = product;
            if (key?.GetValue("DisplayVersion") is string release) windows += " " + release;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { }
        string? startup = null;
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WbioSrvc");
            startup = service?.GetValue("Start") switch
            {
                2 => "AutomaticStart", 3 => "ManualStart", 4 => "DisabledStart", _ => null
            };
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException) { }
        // Even a policy query can wait for the biometric service to finish stopping.
        if (!queryWinBio) return new(build, windows, default, default, default, startup);
        var ess = ReadEss(out var supported);
        return new(build, windows, ReadPolicy(false), ReadPolicy(true), ess, startup, supported);
    }
}
