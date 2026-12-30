using System.Windows.Input;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl.ViewModels;

// A missing reason means the action is available. It does not predict the result of a driver call.
public sealed record FeatureRow(string Name, string? Reason)
{
    public string Status => T(Reason ?? "Available");
    public bool Available => Reason == null;
}

public sealed class FeatureAvailability
{
    public bool HasScanner { get; }
    public bool HasDriverVersion { get; }
    public bool HasInf { get; }
    public bool HasDeviceId { get; }
    public bool HasInstance { get; }
    public bool HasDriverData => HasDriverVersion || HasInf || HasDeviceId || HasInstance || HasSensor || CanSearch;
    public bool HasSensorName { get; }
    public bool HasMaker { get; }
    public bool HasKind { get; }
    public bool HasFirmware { get; }
    public bool HasSensor { get; }
    public bool Fingerprints { get; }
    public bool CanTouch => Touch == null;
    public bool CanSearch => Search == null;
    public bool CanRestart => Restart == null;
    public bool CanService => Service == null;
    public bool Direct => Vendor == null;
    public bool CanRead { get; }
    public bool HasIndicator { get; }
    public bool HasCounter { get; }
    public bool CanRecognize { get; }
    public bool CanInstall { get; }
    public bool ShowMemory => HasSensor || HasCounter;
    public bool HasSamples { get; }
    public string? Account { get; }
    public string? Touch { get; }
    public string? Search { get; }
    public string? Restart { get; }
    public string? Service { get; }
    public string? Vendor { get; }
    public IReadOnlyList<FeatureRow> Rows { get; }

    internal FeatureAvailability(BiometricDeviceInfo? reader, bool admin, bool restartSupported, bool serviceReady,
        bool serviceDisabled, bool biometricsDisabled, bool listKnown, IEnumerable<EnrolledFingerItem> items,
        bool samples, ChipCountResult? chip, DriverOffer? offer, string? deviceProblem = null,
        string? model = null, string? maker = null, uint kind = 0, bool indicator = false, WbdiReading? reading = null,
        bool serviceStopping = false)
    {
        static bool Present(string? value) => !string.IsNullOrWhiteSpace(value) && value != "—";
        HasScanner = reader != null;
        HasDriverVersion = Present(reader?.DriverVersion);
        HasInf = Present(reader?.DriverInf);
        HasDeviceId = Present(reader?.DeviceId);
        HasInstance = Present(reader?.InstanceId);
        string? missing = reader == null ? "NoScanner" : null;
        string? target = missing ?? (!HasTarget(reader) ? "NoPath" : null);
        string? rights = admin ? null : "NeedsAdmin";
        Service = serviceDisabled ? "DisabledStart" : !serviceReady ? "UnknownState" : rights;
        Search = target ?? DriverUpdateService.SearchBlocker(reader!);
        Restart = target ?? (!restartSupported ? "FeatureUnsupported" : rights);
        Touch = missing ?? deviceProblem ?? (biometricsDisabled ? "BiometricsOff" :
            serviceDisabled ? "ServiceOff" : reader?.WinBioUnitId is > 0 ? null : "NoWinBio");
        HasSensor = Touch == null;
        string? list = Touch ?? (!listKnown ? "ListUnavailable" : null);
        Fingerprints = list == null;
        if (serviceStopping && HasSensor) Touch = "ServiceBusy";
        HasSamples = HasSensor && samples;
        HasSensorName = HasSensor && Present(model);
        HasMaker = HasSensor && Present(maker);
        HasKind = HasSensor && kind is 1 or 2;
        HasFirmware = HasSensor && Present(reader?.FirmwareVersion);
        Account = Touch ?? list;
        var slots = items.Where(i => i.IsCurrentUser && i.UnitId == reader?.WinBioUnitId)
            .GroupBy(i => i.SubFactor).Where(g => g.Count() == 1 && WinBioNative.IsFingerSlot(g.Key))
            .Select(g => g.Key).ToArray();
        string? existing = Account ?? (slots.Length > 0 ? null : items.Any() ? "UnknownSlot" : "NoPrints");
        CanRecognize = existing == null;
        string? replacement = existing ?? (slots.Any(slot => slot is >= 1 and <= 10) ? null : "NoNamedFinger");
        Vendor = missing ?? (!IsVendor(reader) ? "FeatureUnsupported" : target ?? deviceProblem ?? rights);
        HasCounter = Direct && SynapticsIoctls.KnownCounter(reader!.VidPid, reader.DriverVersion);
        CanRead = HasCounter || HasSensor && target == null && admin;
        string? light = Touch ?? target ?? rights ?? ((reading?.SupportsIndicator ?? indicator) ? null : "FeatureUnsupported");
        HasIndicator = light == null;
        if (HasIndicator && reading is { Enabled: null }) light = "IndicatorReadFailed";
        string? counter = Vendor ?? (!HasCounter ? "CountUnconfirmed" :
            chip is { Success: false } ? "ReadFailed" : chip is { ReportedCount: null } ? "CountUnconfirmed" : null);
        string? install = Search ?? rights ?? (offer == null ? "NeedsOffer" :
            offer.AmbiguousTarget ? "AmbiguousTarget" : offer.Interactive ? "Interactive" : offer.MissingTerms ? "TermsMissing" : null);
        CanInstall = install == null;
        Rows = [
            new(T("ManageService"), Service),
            new(T("ListPrints"), list), new(T("EnrollmentTitle"), Account),
            new(T("LogRecognition"), existing), new(T("DeleteFinger"), existing), new(T("ReplaceTitle"), replacement),
            new(T("TestTitle"), Touch), new(T("Indicator"), light), new(T("SoftTitle"), Restart),
            new(T("DriverSearch"), Search), new(T("InstallDriver"), install),
            new(T("StorageCount"), counter), new(T("EraseTitle"), Vendor), new(T("OwnershipTitle"), Vendor)
        ];
    }

    internal static bool HasTarget(BiometricDeviceInfo? reader) => reader != null &&
        !string.IsNullOrWhiteSpace(reader.InstanceId) && !string.IsNullOrWhiteSpace(reader.DevicePath);

    internal static bool IsVendor(BiometricDeviceInfo? reader) =>
        reader?.SupportsSyna123Ioctls == true && SynapticsIoctls.IsSyna123Supported(reader.InstanceId);
}

public sealed partial class MainViewModel
{
    public FeatureAvailability Features { get; private set; } = null!;
    private bool ServiceDisabled => _hello.Startup == "DisabledStart";
    private bool BiometricsDisabled => _hello.Biometrics.Key == "Disabled";
    private string? DeviceProblem => _sensorStatus is "SensorMissing" or "SensorDisabled" or "SensorReboot" or "Error" or "NotReady" ? _sensorStatus : null;

    private void UpdateFeatures()
    {
        PublishFeatures(new(SelectedDevice, IsAdmin, SensorDevice.RestartSupported, HasServiceAction,
            ServiceDisabled, BiometricsDisabled, _enrollmentsKnown, EnrolledFingers,
            _guide.Total > 0, _chip, Offer, DeviceProblem, ReaderModel, SensorMaker, _sensorType,
            _capabilities?.HasFlag(Capability.Indicator) == true, _reading, ServiceStopping));
    }

    internal void PublishFeatures(FeatureAvailability features)
    {
        Features = features;
        OnPropertyChanged(nameof(Features));
        CommandManager.InvalidateRequerySuggested();
    }

    internal void CheckActivePage()
    {
        // Overview and Log always have system or session information.
        if ((IsFingersPage && !Features.Fingerprints) || (IsResetPage && !Features.HasScanner))
            IsOverviewPage = true;
    }
}
