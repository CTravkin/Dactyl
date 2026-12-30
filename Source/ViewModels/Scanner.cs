using System.Windows.Input;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed partial class MainViewModel
{
    // WinBio reports these capabilities for the selected unit, independent of vendor IOCTL support.
    [Flags]
    private enum Capability : uint { Matching = 2, Database = 4, Processing = 8, Encryption = 16, Indicator = WbdiSensor.IndicatorCapability }

    private Capability? _capabilities;
    private uint _sensorType;
    private EnrollmentGuide _guide;
    private DateTime? _readAt;
    private CancellationTokenSource? _touchTest;
    private string _touchHint = "TestHint";

    public string SensorName => ReaderModel == "—" ? T("SensorFallback") : ReaderModel;
    public string SensorMaker { get; private set; } = "—";
    public string SensorKind => _sensorType switch { 1 => T("SwipeSensor"), 2 => T("TouchSensor"), _ => "—" };
    public string FirmwareLabel => SelectedDevice?.FirmwareVersion ?? "—";
    public string UnitLabel => SelectedDevice?.WinBioUnitId?.ToString() ?? "—";
    public string BuiltInStorage => CapabilityText(Capability.Database);
    public string Processing => CapabilityText(Capability.Processing, true);
    public string Matching => CapabilityText(Capability.Matching, true);
    public string Encryption => CapabilityText(Capability.Encryption);
    public string Indicator => CapabilityText(Capability.Indicator);

    private string CapabilityText(Capability flag, bool verb = false) =>
        _capabilities is not { } flags ? "—" : flags.HasFlag(flag)
            ? T(verb ? "IsSupported" : "Supported") : T(verb ? "EssUnsupported" : "No");

    private bool SwipeSensor => _sensorType == 1;
    public string SampleLabel => T(SwipeSensor ? "SwipeCount" : "SampleCount");
    public string SampleCount => _guide.Total > 0 ? _guide.Total.ToString() : "—";
    public string? SampleHint => SwipeSensor || _guide is { Center: 0, Top: 0, Bottom: 0, Left: 0, Right: 0 } ? null :
        string.Join("\n", $"{T("ZoneCenter")}  {_guide.Center}", $"{T("ZoneTop")}  {_guide.Top}",
            $"{T("ZoneBottom")}  {_guide.Bottom}", $"{T("ZoneLeft")}  {_guide.Left}", $"{T("ZoneRight")}  {_guide.Right}");

    internal void SetSensorInfo(WinBioNative.WINBIO_UNIT_SCHEMA? unit, EnrollmentGuide guide = default)
    {
        _capabilities = (Capability?)unit?.Capabilities;
        _sensorType = unit?.SensorSubType ?? 0;
        SensorMaker = string.IsNullOrWhiteSpace(unit?.Manufacturer) ? "—" : unit.Value.Manufacturer;
        _guide = guide;
        foreach (string field in new[] { nameof(SensorName), nameof(SensorMaker), nameof(SensorKind), nameof(UnitLabel),
            nameof(FirmwareLabel), nameof(BuiltInStorage), nameof(Processing), nameof(Matching), nameof(Encryption),
            nameof(Indicator), nameof(TouchHint), nameof(SampleLabel), nameof(SampleCount), nameof(SampleHint) }) OnPropertyChanged(field);
    }

    public string LastRead => _readAt?.ToString("HH:mm:ss") ?? "—";
    public string StorageHint => _chip switch
    {
        { Success: false } => T("ReadFailed"),
        { ReportedCount: null } => T("CountUnconfirmed"),
        _ => HasDevice && !SupportsSyna123 ? T("ITOnly") : ""
    };

    private WbdiReading? _reading;
    public string? WbdiVersion => _reading?.Version;
    public bool HasWbdi => WbdiVersion != null;
    public bool IndicatorKnown => _reading?.Enabled != null;
    public bool IndicatorEnabled => _reading?.Enabled == true;
    public string IndicatorState => IndicatorKnown ? T(IndicatorEnabled ? "IndicatorOn" : "IndicatorOff") : "";
    public ICommand IndicatorCommand { get; }
    private bool IndicatorReadFailed => _reading is { Enabled: null } &&
        (_reading.SupportsIndicator ?? _capabilities?.HasFlag(Capability.Indicator)) == true;

    internal void SetReading(WbdiReading? reading)
    {
        _reading = reading;
        foreach (var field in new[] { nameof(WbdiVersion), nameof(HasWbdi), nameof(IndicatorKnown),
            nameof(IndicatorEnabled), nameof(IndicatorState) }) OnPropertyChanged(field);
        if (HasWbdi) LogChange("wbdi", $"WBDI: {WbdiVersion}", LogLevel.Debug);
        if (IndicatorKnown && _operation != Area.Indicator) Log(LogLevel.Info, $"{T("Indicator")}: {IndicatorState}");
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ChangeIndicatorAsync(BiometricDeviceInfo device, bool enabled)
    {
        var reading = IsAdmin ? await Task.Run(() =>
        {
            var result = _ioctl.SetIndicator(device, enabled);
            DeviceDiscoveryService.RequirePresent(device);
            return result;
        }) : (await MaintainAsync(enabled ? MaintenanceAction.IndicatorOn : MaintenanceAction.IndicatorOff,
            device)).Reading ?? throw new InvalidOperationException(T("IndicatorFailed"));
        SetReading(reading);
        if (reading.Enabled != enabled) ShowWarningKey("IndicatorFailed");
        else Result(LogLevel.Success, $"{T("Indicator")}: {IndicatorState}");
    }

    public ICommand TouchCommand { get; }
    private bool ServiceStopping => _serviceState == AdvApi32Native.SERVICE_STOP_PENDING;
    public string TouchAction => T(_touchTest == null ? "TestButton" : "Cancel");
    public string TouchHint => SensorHint(_touchHint);

    private string SensorHint(string key) => T(SwipeSensor ? key switch
    {
        "Touch" => "SwipeFinger",
        "TestHint" => "SwipeTestHint",
        "TouchDetected" => "SwipeDetected",
        "BadCapture" => "BadSwipe",
        _ => key
    } : key);

    private void SetTouchHint(string key)
    {
        _touchHint = key;
        OnPropertyChanged(nameof(TouchHint));
        OnPropertyChanged(nameof(TouchAction));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task TestTouchAsync()
    {
        if (_touchTest != null) { CancelScan(_touchTest); return; }
        if (!TouchCommand.CanExecute(null) || SelectedDevice is not { WinBioUnitId: not null } device) return;
        RefreshServiceStatus();
        await RunTouchTestAsync(token => Task.Run(() => _winBio.DetectTouch(device, token), token));
    }

    internal async Task RunTouchTestAsync(Func<CancellationToken, Task<bool>> detect)
    {
        if (!IsIdle || _touchTest != null || ServiceStopping) return;
        using var test = new CancellationTokenSource();
        _touchTest = test;
        string result = "TestHint";
        bool completed = false;
        try
        {
            await RunAsync(async () =>
            {
                SetTouchHint("Touch");
                try
                {
                    test.Token.ThrowIfCancellationRequested();
                    bool selected = await detect(test.Token);
                    result = selected ? "TouchDetected" : "OtherSensor";
                }
                catch (OperationCanceledException) when (test.IsCancellationRequested) { }
                catch (MaintenanceBusyFailure) { result = "MaintenanceBusy"; }
                catch (Exception ex)
                {
                    Log(LogLevel.Error, Journal.Error(ex));
                    result = "TestFailed";
                }
                if (test.IsCancellationRequested) Result(LogLevel.Info, T("OperationCanceled"));
                else
                {
                    completed = true;
                    Result(result == "TouchDetected" ? LogLevel.Success : LogLevel.Warning, SensorHint(result));
                }
            }, Area.Touch);
        }
        finally
        {
            _touchTest = null;
            SetTouchHint(completed ? result : "TestHint");
        }
    }
}
