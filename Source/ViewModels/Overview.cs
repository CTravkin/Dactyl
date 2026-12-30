using System.Windows.Input;
using Dactyl.Native;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed partial class MainViewModel
{
    private HelloSettings _hello = new("—", "—", default, default, default);
    public string Rights => T(IsAdmin ? "Administrator" : "Standard");
    public string Build => _hello.Build;
    public string WindowsEdition => _hello.Windows;
    public string Biometrics => _hello.Biometrics.Value;
    public string BiometricsHint => _hello.Biometrics.Hint("BiometricsTip");
    public string Logon => _hello.Logon.Value;
    public string LogonHint => _hello.Logon.Hint("LogonTip");
    public string Ess => _hello.Ess.Value;
    public string EssSupport => _hello.EssCapable is bool capable ? T(capable ? "Supported" : "No") : "—";
    public string EssState => _hello.EssCapable == false ? "—" : Ess;
    public string EssHint => _hello.Ess.Hint("EssTip") + Environment.NewLine + T("EssSupport") + " — " + EssSupport;
    public string ServiceStartup => _hello.Startup == null ? "—" : T(_hello.Startup);

    internal enum Area { General, Fingerprint, Delete, Refresh, Service, Sensor, Driver, Hello, Touch, Read, ReadIndicator, Indicator, Erase, ResetOwner }
    internal Func<Area, bool>? InView { get; set; }
    private Area _operation;
    private string? _serviceMessage, _sensorMessage;
    private int _serviceRevision, _sensorRevision, _toastRevision;
    private bool _serviceError, _sensorError;
    public bool ReadingIndicator => _operation == Area.ReadIndicator;
    public bool ReadingScanner => _operation == Area.Read;
    public bool ErasingDatabase => _operation == Area.Erase;
    public bool ResettingOwner => _operation == Area.ResetOwner;
    public bool TestingTouch => _operation == Area.Touch;
    public bool Refreshing => _operation == Area.Refresh;
    public string RefreshText => T(Refreshing ? "Refreshing" : "Refresh");
    public bool ManagingService => _operation == Area.Service;
    public bool RestartingSensor => _operation == Area.Sensor;
    public bool ServiceRunning => !ServiceDisabled && _serviceMessage == null && _serviceState == AdvApi32Native.SERVICE_RUNNING;
    public bool ServiceError => _serviceError;
    private string _sensorStatus = "Unknown";
    public bool SensorError => _sensorMessage != null ? _sensorError : _sensorStatus is not ("Running" or "Unknown");
    public bool SensorRunning => _sensorMessage == "Restarted" || _sensorMessage == null && _sensorStatus == "Running";
    internal void RefreshSensorStatus()
    {
        uint? problem = null;
        var status = SelectedDevice == null ? "Unknown" : SensorDevice.Status(SelectedDevice.InstanceId, out problem);
        if (SelectedDevice != null)
        {
            if (status == "SensorMissing" && IsIdle)
            {
                ReaderUnavailable("Disconnected");
                return;
            }
            if (status == "SensorMissing") ObserveReader(null);
            else if (status != "Unknown") ObserveReader(SelectedDevice.InstanceId);
            LogChange("pnp", $"PnP: {T(status)}" + (problem is uint code ? $" ({T("LogProblem")} {code})" : ""),
                status == "Running" ? LogLevel.Info : LogLevel.Warning, (status, problem));
        }
        if (_sensorStatus == status) return;
        _sensorStatus = status;
        if (IsIdle && HasDevice)
        {
            _refreshPending = true;
            UpdateFeatures();
            CheckActivePage();
        }
        if (!RestartingSensor) SetNotice(Area.Sensor, null);
    }
    public string ServiceText => _serviceMessage != null ? T(_serviceMessage) : ServiceDisabled ? T("DisabledStart") : WbioStatusText;
    public string? ServiceHint => _serviceMessage == null && _serviceState == 0 ? T("UnknownState") : null;
    public string SensorText => T(_sensorMessage ?? _sensorStatus);
    public ICommand DismissCommand { get; private set; } = null!;
    public bool ToastWarning { get; private set; }

    private Func<string>? _toastMessage;

    internal void Toast(string key, bool warning = true) => Toast(() => T(key), warning);

    private void Toast(Func<string> message, bool warning)
    {
        if (ShowToast && ToastWarning && !warning) return;
        _toastMessage = message;
        ToastWarning = warning;
        OnPropertyChanged(nameof(ToastWarning));
        ToastText = message();
        ShowToast = true;
        _ = ExpireAsync(Area.General, ++_toastRevision);
    }

    private void Dismiss()
    {
        _toastRevision++;
        _toastMessage = null;
        ShowToast = false;
        ToastText = "";
    }

    private async Task ExpireAsync(Area area, int revision)
    {
        await Task.Delay(TimeSpan.FromSeconds(7));
        if (area == Area.General && revision == _toastRevision) Dismiss();
        else if (area == Area.Service && revision == _serviceRevision) SetNotice(area, null);
        else if (area == Area.Sensor && revision == _sensorRevision) SetNotice(area, null);
    }

    private int SetNotice(Area area, string? key, bool error = false)
    {
        if (area == Area.Service)
        {
            _serviceMessage = key;
            _serviceError = error;
            OnPropertyChanged(nameof(ServiceText));
            OnPropertyChanged(nameof(ServiceRunning));
            OnPropertyChanged(nameof(ServiceHint));
            OnPropertyChanged(nameof(ServiceError));
            return ++_serviceRevision;
        }
        _sensorMessage = key;
        _sensorError = error;
        OnPropertyChanged(nameof(SensorText));
        OnPropertyChanged(nameof(SensorRunning));
        OnPropertyChanged(nameof(SensorError));
        return ++_sensorRevision;
    }

    internal void Feedback(Area area, string key, bool error = false)
    {
        Result(error ? LogLevel.Warning : LogLevel.Success, T(key));
        bool onPage = IsOverviewPage || IsFingersPage && area == Area.Service || IsResetPage && area == Area.Sensor;
        bool visible = onPage && (area != Area.Sensor || HasDevice) && (InView?.Invoke(area) ?? true);
        if (!visible)
        {
            SetNotice(area, null);
            Toast(key, error);
            return;
        }
        int revision = SetNotice(area, key, error);
        if (!error) _ = ExpireAsync(area, revision);
    }

    private void OperationChanged()
    {
        DriverChanged();
        foreach (string name in new[] { nameof(ReadingScanner), nameof(ReadingIndicator), nameof(ErasingDatabase), nameof(ResettingOwner),
            nameof(TestingTouch), nameof(Refreshing), nameof(RefreshText),
            nameof(ManagingService), nameof(RestartingSensor) }) OnPropertyChanged(name);
    }

    private void ReaderUnavailable(string reason)
    {
        _unresolvedReader ??= SelectedDevice;
        if (reason == "Disconnected") ObserveReader(null);
        SelectedDevice = null;
        SetReaders([]);
        ClearEnrollments();
        ClearChip();
        ReaderModel = "—";
        SetSensorInfo(null);
        SetTouchHint("TestHint");
        ClearOffers();
        HelloError = false;
        UpdateFeatures();
        CheckActivePage();
        SyncRecognition();
        Toast(reason);
    }

    private void OverviewFailure(Area area, Exception ex)
    {
        if (ex is WinBioFailure && area is Area.Refresh or Area.Sensor or Area.Read or Area.ReadIndicator) ObserveWinBio(false);
        var operation = _operationName ?? T(area == Area.Delete ? "DeleteFinger" : area == Area.Refresh ? "Refresh" : "Error");
        Result(LogLevel.Error, $"{operation}: {Journal.Error(ex)}");
        if (ex is MaintenanceBusyFailure)
        {
            if (area is Area.Service or Area.Sensor) Feedback(area, "MaintenanceBusy", true);
            else Toast("MaintenanceBusy");
            return;
        }
        if (ex is MaintenanceFailure)
        {
            bool restoreFailed = ex.Message.Contains(T("RestoreFailed"), StringComparison.Ordinal);
            string Message() => T(area == Area.Erase ? "EraseUnknown" : "ResetUnknown") +
                (restoreFailed ? Environment.NewLine + T("RestoreFailed") : "");
            Result(LogLevel.Warning, Message());
            Toast(Message, true);
            return;
        }
        if (ex.Message == T("ReaderChanged") || ex.Message.StartsWith(T("Disconnected"), StringComparison.Ordinal))
        {
            ReaderUnavailable(ex.Message == T("ReaderChanged") ? "ReaderChanged" : "Disconnected");
            return;
        }
        if (area == Area.Delete)
        {
            Toast(ex is EnrollmentFailure failure ? failure.Key : "RemovalFailed");
            return;
        }
        if (area == Area.Refresh)
        {
            if (HasDevice && IsOverviewPage && (InView?.Invoke(Area.Hello) ?? true))
                HelloError = true;
            else Toast(HasDevice ? "ListFailed" : "ActionFailed");
            return;
        }
        if (area == Area.Service || area == Area.Sensor)
        {
            string[] reasons = ["RestoreFailed", "ServiceChanged", "ServiceBusy", "StartTimeout", "StopTimeout",
                "Denied", "InUse", "NotReady", "Unsupported", "SensorTimeout", "SensorReboot", "OpenDevice"];
            string key = reasons.FirstOrDefault(k => ex.Message.Contains(T(k), StringComparison.Ordinal))
                ?? (area == Area.Sensor ? "SensorFailed" : _serviceMessage == "RestartService" ? "RestartFailed" : "ServiceFailed");
            Feedback(area, key, true);
            return;
        }
        Toast(ex.Message.Contains(T("RestoreFailed"), StringComparison.Ordinal) ? "RestoreFailed" :
            area == Area.Indicator ? "IndicatorFailed" : "ActionFailed");
    }

    private bool _helloError;
    public bool HelloError { get => _helloError; private set => SetField(ref _helloError, value); }
}
