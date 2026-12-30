using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Input;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) _execute(parameter);
    }
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}

public sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly DeviceDiscoveryService _discovery = new();
    private readonly WbioServiceController _wbioController = new();
    private readonly WinBioService _winBio;
    private readonly SynapticsIoctlService _ioctl;
    private readonly MaintenanceSession _maintenance = new();
    public bool NeedsElevation => !IsAdmin && !_maintenance.Active;
    internal bool CanRequestMaintenance => IsAdmin || MaintenanceSession.CanLaunch;

    private Task<MaintenanceReply> MaintainAsync(MaintenanceAction action, BiometricDeviceInfo? reader = null,
        DriverOffer? offer = null, Action<string>? progress = null) =>
        _maintenance.RunAsync(new(action, reader, offer, Strings.LanguageCode),
            progress ?? (_ => { }), message => Log(LogLevel.Info, message));
    private readonly AppSettings _settings;
    private readonly Action<AppThemeMode>? _onThemeChanged;

    private CancellationTokenSource? _identifyCts;

    private string _activePage;
    private AppThemeMode _themeMode = AppThemeMode.System;
    private bool _enrollmentsKnown;

    private BiometricDeviceInfo? _selectedDevice;
    private bool _isBusy;
    private bool _isIdentifying;
    private uint _serviceState;
    private string _wbioStatusText = T("Unknown");
    private string _windowsHelloCountText = "—";
    private string _chipCountText = "—";
    private string _chipCountDetail = T("Unread");
    private string _toastText = string.Empty;
    private bool _showToast;
    private string _identifyStatusText = string.Empty;
    private IdentificationResult? _lastScan;
    private bool _isAdmin;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ActivePage
    {
        get => _activePage;
        set
        {
            if (SetField(ref _activePage, value))
            {
                if (!IsResetPage) CancelScan(_touchTest);
                CommandManager.InvalidateRequerySuggested();
                OnPropertyChanged(nameof(IsOverviewPage));
                OnPropertyChanged(nameof(IsFingersPage));
                OnPropertyChanged(nameof(IsResetPage));
                OnPropertyChanged(nameof(IsLogPage));
                OnPropertyChanged(nameof(IsSettingsPage));
                SyncRecognition();
            }
        }
    }

    public bool IsOverviewPage { get => ActivePage == "Overview"; set { if (value) ActivePage = "Overview"; } }
    public bool IsFingersPage { get => ActivePage == "Fingers"; set { if (value) ActivePage = "Fingers"; } }
    public bool IsResetPage { get => ActivePage == "Reset"; set { if (value) ActivePage = "Reset"; } }
    public bool IsLogPage { get => ActivePage == "Log"; set { if (value) ActivePage = "Log"; } }
    public bool IsSettingsPage { get => ActivePage == "Settings"; set { if (value) ActivePage = "Settings"; } }

    private ChipCountResult? _chip;
    private readonly Action<AppSettings> _save;

    public string Language
    {
        get => _settings.Language;
        set
        {
            var choice = Strings.Normalize(value);
            if (!IsIdle || choice == Language) return;
            _settings.Language = choice;
            Strings.Apply(choice);
            SaveSettings();
            UpdateFeatures();
            RefreshServiceStatus();
            if (_lastScan != null) IdentifyStatusText = ScanMessage(_lastScan);
            else if (IsFingersPage && (IsIdentifying || !ShouldListen)) IdentifyStatusText = RecognitionHint;
            if (_toastMessage != null) ToastText = _toastMessage();
            if (_chip != null) FormatChipDisplay(_chip);
            else ChipCountDetail = HasDevice && !SupportsSyna123 ? T("ITOnly") : T("Unread");
            System.Windows.Data.CollectionViewSource.GetDefaultView(EnrolledFingers).Refresh();
            OnPropertyChanged(string.Empty);
        }
    }

    private void SaveSettings()
    {
        try { _save(_settings); }
        catch (Exception ex)
        {
            Log(LogLevel.Warning, $"{T("SaveError")} ({Journal.Error(ex)})");
            Toast("SaveError");
        }
    }

    public string ComputerName { get; } = Environment.MachineName;
    public string AccountName { get; }
    private string _readerModel = "—";
    public string ReaderModel { get => _readerModel; private set => SetField(ref _readerModel, value); }
    public string ReaderName => SelectedDevice?.DisplayName ?? T("NoReader");

    public AppThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            if (SetField(ref _themeMode, value))
            {
                _settings.Theme = value;
                SaveSettings();
                _onThemeChanged?.Invoke(value);
                OnPropertyChanged(nameof(IsLightTheme));
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(IsSystemTheme));
            }
        }
    }

    public bool IsLightTheme { get => ThemeMode == AppThemeMode.Light; set { if (value) ThemeMode = AppThemeMode.Light; } }
    public bool IsDarkTheme { get => ThemeMode == AppThemeMode.Dark; set { if (value) ThemeMode = AppThemeMode.Dark; } }
    public bool IsSystemTheme { get => ThemeMode == AppThemeMode.System; set { if (value) ThemeMode = AppThemeMode.System; } }

    public string HomePage
    {
        get => _settings.HomePage;
        set
        {
            if (value == null || value == _settings.HomePage) return;
            _settings.HomePage = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    public string AppVersion { get; } = ResolveAppVersion();

    public string RepositoryUrl => "https://github.com/CTravkin/Dactyl";

    internal void OpenRepository(Action<System.Diagnostics.ProcessStartInfo> open)
    {
        try
        {
            open(new(RepositoryUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowWarningKey("OpenRepositoryFailed");
        }
    }

    private static string ResolveAppVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is not null ? $"{v.ToString(3)} ({v.Revision})" : "—";
    }

    public ObservableCollection<EnrolledFingerItem> EnrolledFingers { get; } = new();
    public ObservableCollection<LogEntry> Logs { get; } = new();

    public BiometricDeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        private set
        {
            if (SetField(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(HasDevice));
                OnPropertyChanged(nameof(ReaderName));
                OnPropertyChanged(nameof(UnitLabel));
                OnPropertyChanged(nameof(FirmwareLabel));
                OnPropertyChanged(nameof(StorageHint));
                OnPropertyChanged(nameof(SupportsSyna123));
                RefreshSensorStatus();
                if (!RestartingSensor || value == null) SetNotice(Area.Sensor, null);
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool HasDevice => SelectedDevice is not null;
    public bool SupportsSyna123 => SelectedDevice?.SupportsSyna123Ioctls == true;

    public bool IsAdmin
    {
        get => _isAdmin;
        private set => SetField(ref _isAdmin, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdentifying
    {
        get => _isIdentifying;
        private set => SetField(ref _isIdentifying, value);
    }

    public string WbioStatusText
    {
        get => _wbioStatusText;
        private set => SetField(ref _wbioStatusText, value);
    }

    public bool HasServiceAction => _serviceState is AdvApi32Native.SERVICE_RUNNING or AdvApi32Native.SERVICE_STOPPED;
    public string ServiceActionText => _serviceState switch
    {
        AdvApi32Native.SERVICE_STOPPED => T("ServiceStart"),
        AdvApi32Native.SERVICE_RUNNING => T("ServiceRestart"),
        _ => string.Empty
    };

    internal void RefreshServiceStatus()
    {
        var status = _wbioController.GetStatus();
        SetServiceStatus(status.ok ? status.state : 0, status.text);
    }

    internal void SetServiceStatus(uint state, string text)
    {
        if (state is not (AdvApi32Native.SERVICE_STOPPED or AdvApi32Native.SERVICE_RUNNING or
            AdvApi32Native.SERVICE_START_PENDING or AdvApi32Native.SERVICE_STOP_PENDING)) state = 0;
        WbioStatusText = state == 0 ? T("Unknown") : text;
        LogChange("service", $"WbioSrvc: {text}", state == 0 ? LogLevel.Warning : LogLevel.Info, state == 0 ? text : state);
        OnPropertyChanged(nameof(ServiceText));
        if (state == _serviceState) return;
        _serviceState = state;
        // An outstanding identify/locate request can keep SCM in STOP_PENDING.
        // Drain it before the service stops and obtain a fresh snapshot on return.
        if (state == AdvApi32Native.SERVICE_STOP_PENDING)
        {
            _waitingForService = true;
            CancelScan(_touchTest);
            SyncRecognition();
        }
        // Reattach after service recovery even when the PnP set did not change.
        if ((IsIdle || TestingTouch) && HasDevice && state == AdvApi32Native.SERVICE_RUNNING &&
            (_waitingForService || !_enrollmentsKnown || (IsFingersPage && _focused && !IsIdentifying)))
            _refreshPending = true;
        if (IsIdle) UpdateFeatures();
        if (!ManagingService) SetNotice(Area.Service, null);
        OnPropertyChanged(nameof(ServiceHint));
        OnPropertyChanged(nameof(ServiceRunning));
        OnPropertyChanged(nameof(HasServiceAction));
        OnPropertyChanged(nameof(CanEnroll));
        OnPropertyChanged(nameof(ServiceActionText));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ManageServiceAsync()
    {
        var expected = _serviceState;
        RefreshServiceStatus();
        if (expected != _serviceState)
        {
            Feedback(Area.Service, "ServiceChanged", true);
            return;
        }
        if (!ServiceCommand.CanExecute(null)) return;

        bool restart = expected == AdvApi32Native.SERVICE_RUNNING;
        if (restart && !ConfirmationDialog.Restart(null)) return;
        var key = restart ? "RestartService" : "StartService";
        await RunAsync(async () =>
        {
            SetNotice(Area.Service, key);
            BeginOperation(key);
            if (IsAdmin)
                await Task.Run(() => _wbioController.StartOrRestart(expected, message => Log(LogLevel.Info, message)));
            else await MaintainAsync(restart ? MaintenanceAction.RestartService : MaintenanceAction.StartService);
            await RefreshAfterOperationAsync();
            Feedback(Area.Service, restart ? "ServiceRestarted" : "ServiceStarted");
        }, area: Area.Service);
    }

    public string WindowsHelloCountText
    {
        get => _windowsHelloCountText;
        private set => SetField(ref _windowsHelloCountText, value);
    }

    public string ChipCountText
    {
        get => _chipCountText;
        private set => SetField(ref _chipCountText, value);
    }

    public string ChipCountDetail
    {
        get => _chipCountDetail;
        private set => SetField(ref _chipCountDetail, value);
    }

    public string ToastText
    {
        get => _toastText;
        private set => SetField(ref _toastText, value);
    }

    public bool ShowToast
    {
        get => _showToast;
        private set => SetField(ref _showToast, value);
    }

    public string IdentifyStatusText
    {
        get => _identifyStatusText;
        internal set => SetField(ref _identifyStatusText, value);
    }

    public ICommand ServiceCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ReadScannerCommand { get; }
    public ICommand ReadIndicatorCommand { get; }
    public ICommand EraseDatabaseCommand { get; }
    public ICommand RestartSensorCommand { get; }
    public ICommand ResetOwnershipCommand { get; }
    public ICommand DeleteFingerCommand { get; }
    public ICommand EnrollCommand { get; }
    public ICommand OpenRepositoryCommand { get; }
    public ICommand CopyLogCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand NavigateCommand { get; }

    public MainViewModel(AppSettings? settings = null, Action<AppThemeMode>? onThemeChanged = null,
        Action<AppSettings>? save = null)
    {
        _settings = settings ?? ThemeService.LoadSettings();
        _settings.Language = Strings.Normalize(_settings.Language);
        _save = save ?? ThemeService.SaveSettings;
        _onThemeChanged = onThemeChanged;
        _themeMode = _settings.Theme;
        _activePage = _settings.HomePage;

        _expiry.Tick += (_, _) => ClearMatch(RecognitionHint);
        _winBio = new WinBioService(Log);
        _ioctl = new SynapticsIoctlService(_wbioController, Log);

        using var id = WindowsIdentity.GetCurrent();
        AccountName = id.Name;
        IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        _maintenance.Changed += () =>
        {
            if (_closed) return;
            SetDriverPending(_maintenance.DriverPending);
            OnPropertyChanged(nameof(NeedsElevation));
            UpdateFeatures();
        };

        DismissCommand = new RelayCommand(_ => Dismiss());
        InitializeDriverCommands();
        ServiceCommand = new RelayCommand(async _ => await ManageServiceAsync(),
            _ => IsIdle && Features.CanService);
        RefreshCommand = new RelayCommand(async _ => await RefreshAllAsync(), _ => IsIdle && !ServiceStopping);
        TouchCommand = new RelayCommand(async _ => await TestTouchAsync(),
            _ => _touchTest != null || IsIdle && IsResetPage && Features.CanTouch && !ServiceStopping);
        ReadScannerCommand = DeviceCommand(Area.Read, ReadScannerAsync, () => CanUseDevice && Features.CanRead);
        ReadIndicatorCommand = DeviceCommand(Area.ReadIndicator, ReadScannerAsync,
            () => CanUseDevice && Features.HasIndicator && !IndicatorKnown);
        IndicatorCommand = new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device && _reading?.Enabled is bool current &&
                ConfirmationDialog.Maintenance(device, current ? "IndicatorOff" : "IndicatorOn") &&
                ReferenceEquals(device, SelectedDevice) &&
                _reading?.Enabled == current && CanChangeIndicator)
                await RunAsync(() => ChangeIndicatorAsync(device, !current), Area.Indicator);
        }, _ => CanChangeIndicator);
        EraseDatabaseCommand = DeviceCommand(Area.Erase, EraseDatabaseAsync, () => CanUseVendor);
        RestartSensorCommand = new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device && ConfirmationDialog.Restart(device) && ReferenceEquals(device, SelectedDevice) && Features.CanRestart)
                await RunAsync(() => RestartSensorAsync(device), area: Area.Sensor);
        }, _ => IsIdle && Features.CanRestart);
        ResetOwnershipCommand = DeviceCommand(Area.ResetOwner, ResetOwnershipAsync, () => CanUseVendor);
        DeleteFingerCommand = new RelayCommand(async p =>
        {
            if (p is EnrolledFingerItem item && SelectedDevice is { } device)
                await RunAsync(() => DeleteFingerAsync(device, item), Area.Delete);
        }, CanDelete);
        EnrollCommand = new RelayCommand(async p =>
        {
            if (SelectedDevice is not { } device) return;
            await RunAsync(async () =>
            {
                var dialog = new EnrollmentDialog(_winBio, device, AccountName, EnrolledFingers.ToArray(),
                    p is byte slot ? slot : (byte)0, SwipeSensor) { Owner = Application.Current.MainWindow };
                dialog.ShowDialog();
                if (dialog.Started) await RefreshAfterOperationAsync();
            }, Area.Fingerprint);
        }, _ => IsIdle && CanEnroll);
        OpenRepositoryCommand = new RelayCommand(_ => OpenRepository(info => System.Diagnostics.Process.Start(info)?.Dispose()));
        CopyLogCommand = new RelayCommand(_ => CopyLog(Clipboard.SetText));
        ClearLogCommand = new RelayCommand(_ =>
        {
            Logs.Clear();
            _truncated = false;
            _logged.Clear();
        });
        NavigateCommand = new RelayCommand(p => { if (p is string page) ActivePage = page; },
            p => p is "Fingers" ? Features.Fingerprints : p is "Reset" && Features.HasScanner);

        Log(LogLevel.Info, $"Dactyl {AppVersion}");
        Log(LogLevel.Info, $"{T("Rights")}: {Rights}");
        RefreshServiceStatus();
        UpdateFeatures();
    }

    private bool _driverPending;
    internal void SetDriverPending(bool pending)
    {
        if (_driverPending == pending) return;
        _driverPending = pending;
        if (!pending) _refreshPending = true;
        OnPropertyChanged(nameof(IsIdle));
        CommandManager.InvalidateRequerySuggested();
    }

    // A disconnected driver worker may still be installing. Disable device actions
    // and polling, but keep the window closable when no UI operation is active.
    public bool IsIdle => !IsBusy && !_driverPending;
    private bool CanChangeIndicator => CanUseDevice && IsResetPage && Features.HasIndicator && IndicatorKnown;
    private bool CanUseDevice => IsIdle && !ServiceStopping && CanRequestMaintenance && FeatureAvailability.HasTarget(SelectedDevice);
    private bool CanUseVendor => IsIdle && Features.Direct && CanReadStorage(SelectedDevice, CanRequestMaintenance);

    internal static bool CanReadStorage(BiometricDeviceInfo? device, bool elevated) =>
        elevated && FeatureAvailability.HasTarget(device) && FeatureAvailability.IsVendor(device);
    public bool CanEnroll => !ServiceStopping && HasEnrollmentList;
    internal bool HasEnrollmentList => _enrollmentsKnown && SelectedDevice?.WinBioUnitId > 0 &&
        !BiometricsDisabled && !ServiceDisabled && DeviceProblem == null;

    private ICommand DeviceCommand(Area area, Func<BiometricDeviceInfo, Task> operation, Func<bool> enabled)
        => new RelayCommand(async _ =>
        {
            if (SelectedDevice is not { } device) return;
            string action = area switch
            {
                Area.Read or Area.ReadIndicator => "Read",
                Area.Erase => "Clear",
                Area.ResetOwner => "ResetOwner",
                _ => throw new ArgumentOutOfRangeException(nameof(area))
            };
            if (!ConfirmationDialog.Maintenance(device, action)) return;
            if (!ReferenceEquals(device, SelectedDevice) || !enabled()) return;
            await RunAsync(() => operation(device), area);
        }, _ => enabled());

    private bool CanDelete(object? parameter) =>
        IsIdle && CanEnroll && parameter is EnrolledFingerItem item && EnrolledFingers.Contains(item) &&
        CanRemove(item);

    internal bool CanRemove(EnrolledFingerItem item) =>
        item.UnitId == SelectedDevice?.WinBioUnitId && item.IsCurrentUser && WinBioNative.IsFingerSlot(item.SubFactor) &&
        EnrolledFingers.Count(f => f.SubFactor == item.SubFactor) == 1;

    internal async Task RunAsync(Func<Task> operation, Area area)
    {
        if (!IsIdle) return;
        _operation = area;
        IsBusy = true;
        OperationChanged();
        try
        {
            SyncRecognition();
            await _watch;
            _operationStart = System.Diagnostics.Stopwatch.GetTimestamp();
            string? key = area switch
            {
                Area.Sensor => "SoftTitle", Area.Touch => "TestTitle", Area.Read or Area.ReadIndicator => "ReadStorage", Area.Indicator => "Indicator",
                Area.Erase => "EraseTitle", Area.ResetOwner => "OwnershipTitle", Area.Driver => "InstallDriver",
                _ => null
            };
            if (key != null) BeginOperation(key);
            await operation();
        }
        catch (OperationCanceledException) when (!IsAdmin && area is Area.Service or Area.Sensor or
            Area.Read or Area.ReadIndicator or Area.Indicator or Area.Erase or Area.ResetOwner or Area.Driver)
        {
            if (area is Area.Service or Area.Sensor) SetNotice(area, null);
            Result(LogLevel.Info, T("OperationCanceled"));
        }
        catch (MaintenanceBusyFailure ex)
        {
            // No operation started. Keep the last verified snapshot for this reader.
            OverviewFailure(area, ex);
        }
        catch (Exception ex)
        {
            if (area == Area.Indicator) SetReading(null);
            else if (area is Area.Read or Area.ReadIndicator) ClearChip();
            else if (area is Area.Refresh or Area.Sensor || ex is MaintenanceFailure)
            {
                ClearEnrollments();
                ClearChip();
            }
            if (HasDevice && (area == Area.Delete || ex is MaintenanceFailure { InnerException: not TimeoutException }) &&
                !ex.Message.Contains(T("RestoreFailed"), StringComparison.Ordinal))
                await RefreshAfterOperationAsync();
            OverviewFailure(area, ex);
        }
        finally
        {
            // WinBio kann WbioSrvc bei Bedarf starten. Erst danach den Status anzeigen.
            RefreshServiceStatus();
            RefreshSensorStatus();
            _operationName = null;
            _operationStart = 0;
            UpdateFeatures();
            CheckActivePage();
            IsBusy = false;
            _operation = Area.General;
            OperationChanged();
            SyncRecognition();
        }
    }

    private void ShowWarningKey(string key)
    {
        Result(LogLevel.Warning, T(key));
        Toast(key);
    }

    private void ClearEnrollments()
    {
        _enrollmentsKnown = false;
        EnrolledFingers.Clear();
        WindowsHelloCountText = "—";
        _lastScan = null;
        OnPropertyChanged(nameof(CanEnroll));
        IdentifyStatusText = string.Empty;
    }

    private void ClearChip()
    {
        SetReading(null);
        _chip = null;
        ChipCountText = "—";
        ChipCountDetail = T("Unread");
        _readAt = null;
        OnPropertyChanged(nameof(LastRead));
        OnPropertyChanged(nameof(StorageHint));
    }

    public Task RefreshAllAsync() => RunAsync(RefreshAsync, area: Area.Refresh);

    private Task RefreshAsync() => RefreshAsync(false);

    private async Task RefreshAsync(bool driverChanged, BiometricDeviceInfo? requested = null)
    {
        var previous = requested ?? SelectedDevice ?? _unresolvedReader;
        ReaderModel = "—";
        SetSensorInfo(null);
        SetTouchHint("TestHint");
        ClearOffers();
        HelloError = false;
        if (_operation == Area.Refresh)
        {
            SetNotice(Area.Service, null);
            Dismiss();
        }
        ClearEnrollments();
        ClearChip();
        RefreshServiceStatus();
        bool queryWinBio = !ServiceStopping;
        _hello = await Task.Run(() => HelloSettings.Read(queryWinBio));
        LogSystem();
        foreach (var field in new[] { nameof(Build), nameof(WindowsEdition), nameof(Biometrics), nameof(BiometricsHint),
            nameof(Logon), nameof(LogonHint), nameof(Ess), nameof(EssHint), nameof(EssSupport), nameof(EssState), nameof(ServiceStartup) }) OnPropertyChanged(field);
        List<BiometricDeviceInfo> readers;
        try { readers = await Task.Run(_discovery.EnumerateReaders); }
        catch
        {
            _unresolvedReader = previous;
            SelectedDevice = null;
            SetReaders([]);
            throw;
        }
        var device = SelectReader(readers, previous, driverChanged);
        if (_observedReader != null && !InstancePresent(readers, _observedReader)) ObserveReader(null);
        if (device is null)
        {
            _unresolvedReader = previous;
            SelectedDevice = null;
            SetReaders(readers);
            ShowWarningKey(readers.Count > 0 ? "ReaderChanged" : previous == null ? "NoReader" : "Disconnected");
            return;
        }

        _unresolvedReader = null;
        SelectedDevice = device;
        SetReaders(readers);
        LogReader(device);
        RefreshServiceStatus();
        if (BiometricsDisabled || ServiceDisabled || ServiceStopping || DeviceProblem != null)
        {
            ObserveWinBio(false);
            return;
        }
        if (!SupportsSyna123) ChipCountDetail = T("ITOnly");

        var (unit, databases) = await Task.Run(() =>
            (WinBioService.MatchUnit(device.InstanceId, _winBio.EnumUnits()), _winBio.EnumDatabases()));
        foreach (var db in databases)
        {
            if (db.DatabaseId == new Guid("625AC644-29F2-4D93-B26B-96E97C4C35B1") ||
                db.DatabaseId == new Guid("11CF5CC2-432D-4A2D-968D-B85FC3D163AB"))
                LogChange($"DB{db.DatabaseId}", $"WinBio DB {db.DatabaseId}: Attr=0x{db.Attributes:X}, .DAT={(db.FileExists ? 1 : 0)}", LogLevel.Debug);
        }
        if (unit is null)
        {
            ObserveWinBio(false);
            HelloError = true;
            return;
        }

        ReaderModel = string.IsNullOrWhiteSpace(unit.Value.Model) ? "—" : unit.Value.Model;
        device.WinBioUnitId = unit.Value.UnitId;
        device.FirmwareVersion = unit.Value.FirmwareVersion.ToString();
        SetSensorInfo(unit);
        var (items, guide) = await Task.Run(() => _winBio.ReadAccountAndGuide(device));
        SetSensorInfo(unit, guide);
        ObserveWinBio(true);
        LogSensor(device);
        foreach (var item in items.OrderBy(i => i.SubFactor)) EnrolledFingers.Add(item);
        _enrollmentsKnown = true;
        _waitingForService = false;
        OnPropertyChanged(nameof(CanEnroll));
        WindowsHelloCountText = items.Count.ToString();
        LogChange("count", Journal.HelloCount(items.Count), state: items.Count);
        if (_operation == Area.Refresh) Result(LogLevel.Success, T("LogRefreshed"));
    }

    internal void UpdateChipDisplay(ChipCountResult chip, DateTime? readAt = null)
    {
        _chip = chip;
        _readAt = chip.Success ? readAt ?? DateTime.Now : null;
        FormatChipDisplay(chip);
    }

    private void FormatChipDisplay(ChipCountResult chip)
    {
        OnPropertyChanged(nameof(LastRead));
        OnPropertyChanged(nameof(StorageHint));
        if (!chip.Success)
        {
            ChipCountText = "—";
            ChipCountDetail = chip.ErrorMessage;
        }
        else if (chip.ReportedCount is int count)
        {
            ChipCountText = count.ToString();
            ChipCountDetail = T("Reported");
        }
        else
        {
            ChipCountText = "—";
            ChipCountDetail = $"{chip.Summary} · HEX: {chip.RawHex}";
        }
    }

    private async Task ReadScannerAsync(BiometricDeviceInfo device)
    {
        bool counter = Features.HasCounter;
        WbdiReading reading;
        ChipCountResult? chip;
        try
        {
            if (IsAdmin) (reading, chip) = await Task.Run(() => _ioctl.ReadScanner(device, counter));
            else
            {
                var reply = await MaintainAsync(counter ? MaintenanceAction.ReadCounter : MaintenanceAction.Read, device);
                reading = reply.Reading ?? throw new InvalidOperationException(T("ReadFailed"));
                chip = reply.Count;
            }
        }
        catch (InvalidOperationException ex) when (ex is not MaintenanceBusyFailure &&
            !ex.Message.Contains(T("RestoreFailed"), StringComparison.Ordinal) && ex.Message != T("ServiceBusy"))
        {
            Log(LogLevel.Warning, Journal.Error(ex));
            reading = new();
            chip = counter ? new ChipCountResult { ErrorMessage = Journal.Error(ex) } : null;
        }

        var readAt = DateTime.Now;
        await RefreshAfterOperationAsync();
        if (SelectedDevice is not { } current || !DeviceDiscoveryService.SameReader(device, current)) return;
        SetReading(reading);
        if (chip != null)
        {
            UpdateChipDisplay(chip, readAt);
            Result(!chip.Success ? LogLevel.Error : chip.ReportedCount.HasValue ? LogLevel.Success : LogLevel.Warning,
                chip.Success ? chip.Summary : $"{T("ReadFailed")}: {chip.ErrorMessage}");
        }
        if (IndicatorReadFailed) ShowWarningKey("IndicatorReadFailed");
        else if (reading.Version == null && chip == null) ShowWarningKey("ReadFailed");
        else if (chip == null) Result(LogLevel.Success, T("LogRefreshed"));
    }

    private async Task RefreshAndDisplayCountAsync(BiometricDeviceInfo device, ChipCountResult chip)
    {
        var readAt = DateTime.Now;
        await RefreshAfterOperationAsync();
        if (SelectedDevice is { } current && DeviceDiscoveryService.SameReader(device, current))
            UpdateChipDisplay(chip, readAt);
    }

    internal static string EraseOutcome(ChipCountResult verification) =>
        verification.ReportedCount is int count ? F("Remaining", count) :
        T("EraseUnconfirmed") + " " + (verification.Success ? verification.Summary : verification.ErrorMessage);

    private async Task EraseDatabaseAsync(BiometricDeviceInfo device)
    {
        var verification = IsAdmin ? await Task.Run(() => _ioctl.EraseDatabase(device)) :
            (await MaintainAsync(MaintenanceAction.Erase, device)).Count ?? throw new MaintenanceFailure(new InvalidOperationException());
        Result(LogLevel.Warning, EraseOutcome(verification));
        await ReportMaintenanceAsync(
            () => verification.ReportedCount is int n ? F("Remaining", n) : T("EraseUnconfirmed"),
            () => RefreshAndDisplayCountAsync(device, verification));
    }

    private async Task RestartSensorAsync(BiometricDeviceInfo device)
    {
        SetNotice(Area.Sensor, "SoftTitle");
        bool hadList = _enrollmentsKnown;
        if (IsAdmin)
            await SensorDevice.RestartAsync(device, () => Feedback(Area.Sensor, "SensorTimeout", true));
        else await MaintainAsync(MaintenanceAction.RestartSensor, device,
            progress: key => Feedback(Area.Sensor, key, true));
        // PnP needs elevation. Resolve the new WinBio unit in the caller's account.
        await Task.Run(() => SensorDevice.WaitForReaderAsync(device, _discovery, _winBio));
        await RefreshAfterOperationAsync();
        if (SelectedDevice is null || !DeviceDiscoveryService.SameReader(device, SelectedDevice)) return;
        if (!RestartVerified(_sensorStatus, device.WinBioUnitId.HasValue, SelectedDevice.WinBioUnitId,
            hadList, _enrollmentsKnown))
        {
            Feedback(Area.Sensor, "SensorTimeout", true);
            return;
        }
        Feedback(Area.Sensor, "Restarted");
    }

    internal static bool RestartVerified(string status, bool hadUnit, uint? currentUnit, bool hadList, bool listKnown) =>
        status == "Running" && (!hadUnit || currentUnit is > 0) && (!hadList || listKnown);

    private async Task ResetOwnershipAsync(BiometricDeviceInfo device)
    {
        if (IsAdmin) await Task.Run(() => _ioctl.ResetOwnership(device));
        else await MaintainAsync(MaintenanceAction.ResetOwner, device);
        Result(LogLevel.Warning, T("OwnerUnconfirmed"));
        await ReportMaintenanceAsync(() => T("OwnerUnconfirmed"), () => RefreshAfterOperationAsync());
    }

    internal async Task ReportMaintenanceAsync(Func<string> outcome, Func<Task> refresh)
    {
        // Refresh can raise a second warning, e.g. when the device has disappeared.
        int revision = _toastRevision;
        await refresh();
        var warning = revision != _toastRevision && ShowToast && ToastWarning ? _toastMessage : null;
        Toast(warning == null ? outcome : () => outcome() + Environment.NewLine + warning(), true);
    }

    public EnrolledFingerItem? RemovingFinger { get; private set; }

    private async Task DeleteFingerAsync(BiometricDeviceInfo device, EnrolledFingerItem item)
    {
        await Task.Run(() => _winBio.CheckFinger(device, item));
        using var user = WindowsIdentity.GetCurrent();
        if (!ConfirmationDialog.DeletePrint(item, user.Name, device)) return;
        var before = EnrolledFingers.ToArray();
        BeginOperation("DeleteFinger");
        Dismiss();
        RemovingFinger = item;
        OnPropertyChanged(nameof(RemovingFinger));
        try { await Task.Run(() => _winBio.CheckFinger(device, item, delete: true)); }
        finally
        {
            RemovingFinger = null;
            OnPropertyChanged(nameof(RemovingFinger));
        }
        Log(LogLevel.Info, T("DeleteSent"));
        await RefreshAfterOperationAsync();
        bool removed = _enrollmentsKnown && SelectedDevice is { } current &&
            DeviceDiscoveryService.SameReader(device, current) && current.WinBioUnitId == item.UnitId &&
            WinBioService.RemovalVerified(before, EnrolledFingers, item);
        ReportDeletion(item.SubFactor, removed);
    }

    internal void ReportDeletion(byte slot, bool removed)
    {
        string Message() => removed ? F("Removed", WinBioNative.GetSubFactorName(slot)) : T("RemovalUnconfirmed");
        Result(removed ? LogLevel.Success : LogLevel.Warning, T(removed ? "LogDeleted" : "RemovalUnconfirmed"));
        Toast(Message, warning: !removed);
    }

    private async Task RefreshAfterOperationAsync(bool driverChanged = false)
    {
        try
        {
            // A late STOP_PENDING must not turn a failed operation into a blocking WinBio call.
            RefreshServiceStatus();
            if (ServiceStopping && !driverChanged) return;
            await RefreshAsync(driverChanged);
        }
        catch (Exception ex)
        {
            if (ex is WinBioFailure) ObserveWinBio(false);
            Log(LogLevel.Warning, $"{T("RefreshError")}: {Journal.Error(ex)}");
            Toast("RefreshError");
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
