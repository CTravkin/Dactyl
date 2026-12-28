using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BioKeyReset.Models;
using BioKeyReset.Native;
using BioKeyReset.Services;

namespace BioKeyReset.ViewModels;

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
    private readonly AppSettings _settings;
    private readonly Action<AppThemeMode>? _onThemeChanged;

    private CancellationTokenSource? _identifyCts;

    private string _activePage = "Overview";
    private AppThemeMode _themeMode = AppThemeMode.System;
    private bool _enrollmentsKnown;

    private BiometricDeviceInfo? _selectedDevice;
    private bool _isBusy;
    private bool _isIdentifying;
    private string _busyMessage = string.Empty;
    private uint _serviceState;
    private string _wbioStatusText = T("Unknown");
    private string _windowsHelloCountText = "—";
    private string _chipCountText = "—";
    private string _chipCountDetail = T("Unread");
    private Brush _chipCountBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xBC));
    private string _toastText = string.Empty;
    private bool _showToast;
    private bool _isExpertConfirmed;
    private string _expertConfirmText = string.Empty;
    private string _identifyStatusText = string.Empty;
    private IdentificationResult? _lastScan;
    private bool _scanCanceled;
    private bool _isAdmin;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ActivePage
    {
        get => _activePage;
        set
        {
            if (SetField(ref _activePage, value))
            {
                OnPropertyChanged(nameof(IsOverviewPage));
                OnPropertyChanged(nameof(IsFingersPage));
                OnPropertyChanged(nameof(IsResetPage));
                OnPropertyChanged(nameof(IsLogPage));
                OnPropertyChanged(nameof(IsSettingsPage));
            }
        }
    }

    public bool IsOverviewPage { get => ActivePage == "Overview"; set { if (value) ActivePage = "Overview"; } }
    public bool IsFingersPage { get => ActivePage == "Fingers"; set { if (value) ActivePage = "Fingers"; } }
    public bool IsResetPage { get => ActivePage == "Reset"; set { if (value) ActivePage = "Reset"; } }
    public bool IsLogPage { get => ActivePage == "Log"; set { if (value) ActivePage = "Log"; } }
    public bool IsSettingsPage { get => ActivePage == "Settings"; set { if (value) ActivePage = "Settings"; } }

    private string? _warningKey;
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
            RefreshServiceStatus();
            if (_lastScan != null) IdentifyStatusText = _lastScan.Message;
            else if (_scanCanceled) IdentifyStatusText = T("Canceled");
            if (_warningKey != null) ToastText = T(_warningKey);
            if (_chip != null) UpdateChipDisplay(_chip, logError: false);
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
            Log(LogLevel.Warning, ex.Message);
            Toast("SaveError");
        }
    }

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
                OnPropertyChanged(nameof(CurrentThemeLabel));
            }
        }
    }

    public bool IsLightTheme { get => ThemeMode == AppThemeMode.Light; set { if (value) ThemeMode = AppThemeMode.Light; } }
    public bool IsDarkTheme { get => ThemeMode == AppThemeMode.Dark; set { if (value) ThemeMode = AppThemeMode.Dark; } }
    public bool IsSystemTheme { get => ThemeMode == AppThemeMode.System; set { if (value) ThemeMode = AppThemeMode.System; } }

    public string CurrentThemeLabel => ThemeMode switch
    {
        AppThemeMode.Light => T("Light"),
        AppThemeMode.Dark => T("Dark"),
        _ => $"{T("System")} ({(ThemeService.IsSystemLightTheme() ? T("Light") : T("Dark"))})"
    };

    public string AppVersion { get; } = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is not null ? $"{v.ToString(3)} ({v.Revision})" : "—";
    }

    public ObservableCollection<BiometricDeviceInfo> Devices { get; } = new();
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
                OnPropertyChanged(nameof(SupportsSyna123));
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
        private set
        {
            if (SetField(ref _isIdentifying, value))
            {
                OnPropertyChanged(nameof(IdentifyButtonText));
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string IdentifyButtonText => IsIdentifying ? T("CancelTest") : T("Test");

    public string BusyMessage
    {
        get => _busyMessage;
        private set => SetField(ref _busyMessage, value);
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
        OnPropertyChanged(nameof(ServiceText));
        if (state == _serviceState) return;
        _serviceState = state;
        if (!ManagingService) SetNotice(Area.Service, null);
        OnPropertyChanged(nameof(ServiceHint));
        OnPropertyChanged(nameof(ServiceRunning));
        OnPropertyChanged(nameof(HasServiceAction));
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
        await RunAsync(T(key), async () =>
        {
            SetNotice(Area.Service, key);
            await Task.Run(() => _wbioController.StartOrRestart(expected));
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

    public Brush ChipCountBrush
    {
        get => _chipCountBrush;
        private set => SetField(ref _chipCountBrush, value);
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

    public bool IsExpertConfirmed
    {
        get => _isExpertConfirmed;
        set
        {
            if (SetField(ref _isExpertConfirmed, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public string ExpertConfirmText
    {
        get => _expertConfirmText;
        set
        {
            if (SetField(ref _expertConfirmText, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    private bool CanRunOwnershipReset =>
        CanUseVendor && IsExpertConfirmed &&
        string.Equals(ExpertConfirmText.Trim(), "RESET", StringComparison.Ordinal);

    public string IdentifyStatusText
    {
        get => _identifyStatusText;
        internal set
        {
            if (SetField(ref _identifyStatusText, value))
                OnPropertyChanged(nameof(HasIdentifyStatus));
        }
    }

    public ICommand ServiceCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand DeepCheckChipCommand { get; }
    public ICommand EraseDatabaseCommand { get; }
    public ICommand SoftResetCommand { get; }
    public ICommand ResetOwnershipCommand { get; }
    public ICommand DeleteFingerCommand { get; }
    public ICommand IdentifyCommand { get; }
    public ICommand OpenWindowsHelloCommand { get; }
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

        _winBio = new WinBioService(Log);
        _ioctl = new SynapticsIoctlService(_wbioController, Log);

        using var id = WindowsIdentity.GetCurrent();
        AccountName = id.Name;
        IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);

        DismissCommand = new RelayCommand(_ => Dismiss());
        InitializeDriverCommands();
        ServiceCommand = new RelayCommand(async _ => await ManageServiceAsync(),
            _ => IsIdle && IsAdmin && HasServiceAction);
        RefreshCommand = new RelayCommand(async _ => await RefreshAllAsync(), _ => IsIdle);
        DeepCheckChipCommand = DeviceCommand("ReadStorage", QueryChipCountAsync, () => CanUseVendor);
        EraseDatabaseCommand = DeviceCommand("Erase", EraseDatabaseAsync, () => CanUseVendor);
        SoftResetCommand = new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device && ConfirmationDialog.Restart(device))
                await RunAsync(T("SoftTitle"), () => SoftResetAsync(device), area: Area.Sensor);
        }, _ => CanUseDevice);
        ResetOwnershipCommand = DeviceCommand("Ownership", ResetOwnershipAsync, () => CanRunOwnershipReset);
        DeleteFingerCommand = new RelayCommand(async p =>
        {
            if (p is EnrolledFingerItem item && SelectedDevice is { } device)
                await RunAsync(T("DeleteFinger"), () => DeleteFingerAsync(device, item));
        }, CanDelete);
        IdentifyCommand = new RelayCommand(async _ =>
        {
            if (IsIdentifying) CancelIdentify();
            else await IdentifyAsync();
        }, _ => IsIdentifying || (IsIdle && SelectedDevice?.WinBioUnitId > 0 && _enrollmentsKnown));
        OpenWindowsHelloCommand = new RelayCommand(_ => OpenWindowsHello(), _ => IsIdle);
        CopyLogCommand = new RelayCommand(_ => CopyLog());
        ClearLogCommand = new RelayCommand(_ => Logs.Clear());
        NavigateCommand = new RelayCommand(p => { if (p is string page) ActivePage = page; });

        Log(LogLevel.Info, IsAdmin
            ? F("Started", AppVersion)
            : F("NoAdmin", AppVersion));
    }

    public bool IsIdle => !IsBusy && !IsIdentifying;
    private bool CanUseDevice => IsIdle && IsAdmin && SelectedDevice is { InstanceId.Length: > 0, DevicePath.Length: > 0 };
    private bool CanUseVendor => CanUseDevice && SupportsSyna123;
    public bool HasIdentifyStatus => !string.IsNullOrEmpty(IdentifyStatusText);
    public string EmptyListText => _enrollmentsKnown
        ? T("NoneEnrolled")
        : T("ListUnavailable");

    private ICommand DeviceCommand(string titleKey, Func<BiometricDeviceInfo, Task> operation, Func<bool> enabled)
        => new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device)
                await RunAsync(T(titleKey), () => operation(device));
        }, _ => enabled());

    private bool CanDelete(object? parameter) =>
        IsIdle && _enrollmentsKnown && parameter is EnrolledFingerItem item && EnrolledFingers.Contains(item) &&
        item.UnitId == SelectedDevice?.WinBioUnitId && item.IsCurrentUser && WinBioNative.IsFingerSlot(item.SubFactor);

    internal async Task RunAsync(string title, Func<Task> operation, Area area = Area.General)
    {
        if (!IsIdle) return;
        _operation = area;
        SetBusy(true, area == Area.General ? title + "…" : title);
        OperationChanged();
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            ClearEnrollments();
            ClearChip();
            if (area != Area.General) OverviewFailure(area, ex);
            else
            {
                Log(LogLevel.Error, ex.Message);
                MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            // WinBio kann WbioSrvc bei Bedarf starten. Erst danach den Status anzeigen.
            RefreshServiceStatus();
            SetBusy(false, string.Empty);
            _operation = Area.General;
            OperationChanged();
        }
    }

    private void ShowWarningKey(string key)
    {
        Log(LogLevel.Warning, T(key));
        Toast(key);
    }

    private void ClearEnrollments()
    {
        _enrollmentsKnown = false;
        EnrolledFingers.Clear();
        WindowsHelloCountText = "—";
        _lastScan = null;
        _scanCanceled = false;
        IdentifyStatusText = string.Empty;
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void ClearChip()
    {
        _chip = null;
        ChipCountText = "—";
        ChipCountDetail = T("Unread");
        ChipCountBrush = Brushes.Gray;
    }

    public Task RefreshAllAsync() => RunAsync(T("Refreshing"), RefreshAsync, area: Area.Refresh);

    private Task RefreshAsync() => RefreshAsync(false);

    private async Task RefreshAsync(bool driverChanged)
    {
        var previous = SelectedDevice;
        ReaderModel = "—";
        ClearOffers();
        HelloError = false;
        if (_operation == Area.Refresh)
        {
            SetNotice(Area.Service, null);
            Dismiss();
        }
        ClearEnrollments();
        ClearChip();
        IsExpertConfirmed = false;
        ExpertConfirmText = string.Empty;
        Devices.Clear();
        _hello = await Task.Run(HelloSettings.Read);
        foreach (var field in new[] { nameof(Build), nameof(WindowsEdition), nameof(Biometrics), nameof(BiometricsHint),
            nameof(Logon), nameof(LogonHint), nameof(Ess), nameof(EssHint) }) OnPropertyChanged(field);
        List<BiometricDeviceInfo> readers;
        try { readers = await Task.Run(_discovery.EnumerateReaders); }
        catch
        {
            SelectedDevice = null;
            throw;
        }
        foreach (var reader in readers) Devices.Add(reader);
        var device = previous is null ? readers.FirstOrDefault()
            : readers.SingleOrDefault(d => driverChanged
                ? string.Equals(d.InstanceId, previous.InstanceId, StringComparison.OrdinalIgnoreCase)
                : DeviceDiscoveryService.SameReader(previous, d));
        if (device is null)
        {
            SelectedDevice = null;
            ShowWarningKey(readers.Count > 0 ? "ReaderChanged" : previous == null ? "NoReader" : "Disconnected");
            return;
        }

        SelectedDevice = device;
        Log(LogLevel.Info, device.DiagnosticSummary);
        if (!SupportsSyna123) ChipCountDetail = T("ITOnly");

        var (unit, databases) = await Task.Run(() =>
            (WinBioService.MatchUnit(device.InstanceId, _winBio.EnumUnits()), _winBio.EnumDatabases()));
        foreach (var db in databases)
        {
            if (db.DatabaseId == new Guid("625AC644-29F2-4D93-B26B-96E97C4C35B1") ||
                db.DatabaseId == new Guid("11CF5CC2-432D-4A2D-968D-B85FC3D163AB"))
                Log(LogLevel.Debug, $"WinBio DB {db.DatabaseId}: Attr=0x{db.Attributes:X}, .DAT={db.FileExists}");
        }
        if (unit is null)
        {
            if (IsOverviewPage && (InView?.Invoke(Area.Hello) ?? true)) HelloError = true;
            else ShowWarningKey("NoUnit");
            return;
        }

        ReaderModel = string.IsNullOrWhiteSpace(unit.Value.Model) ? "—" : unit.Value.Model;
        device.WinBioUnitId = unit.Value.UnitId;
        device.FirmwareVersion = unit.Value.FirmwareVersion.ToString();
        Log(LogLevel.Debug, $"WinBio · {T("Unit")} #{unit.Value.UnitId} · {T("Firmware")} {device.FirmwareVersion}.");
        var items = await Task.Run(() => _winBio.EnumCurrentUserEnrollments(device));
        foreach (var item in items) EnrolledFingers.Add(item);
        _enrollmentsKnown = true;
        WindowsHelloCountText = items.Count.ToString();
        OnPropertyChanged(nameof(EmptyListText));
        Log(LogLevel.Info, F("HelloCount", items.Count));
    }

    internal void UpdateChipDisplay(ChipCountResult chip, bool logError = true)
    {
        ClearChip();
        _chip = chip;
        if (!chip.Success)
        {
            ChipCountText = T("Error");
            ChipCountDetail = chip.ErrorMessage;
            if (logError) Log(LogLevel.Warning, chip.ErrorMessage);
        }
        else if (chip.ReportedCount is int count)
        {
            ChipCountText = count.ToString();
            ChipCountDetail = T("Reported");
        }
        else
        {
            ChipCountText = T("Unknown");
            ChipCountDetail = $"{chip.Summary} · HEX: {chip.RawHex}";
        }
    }

    private static bool Confirm(BiometricDeviceInfo device, string title, string message)
        => new ConfirmationDialog(device, title, message) { Owner = Application.Current.MainWindow }.ShowDialog() == true;

    private static string ServiceNotice => T("ServiceNotice");
    private static string VendorNotice => T("VendorNotice");

    private async Task QueryChipCountAsync(BiometricDeviceInfo device)
    {
        if (!Confirm(device, T("ReadStorage"), $"{ServiceNotice}\n\n{T("ReadPrompt")}")) return;
        ClearChip();
        var chip = await Task.Run(() => _ioctl.GetAllRecordsCount(device));
        await RefreshAfterOperationAsync();
        if (SelectedDevice is not null) UpdateChipDisplay(chip);
    }

    internal static string EraseOutcome(ChipCountResult verification) =>
        verification.ReportedCount is int count ? F("Remaining", count) :
        T("EraseUnconfirmed") + " " + (verification.Success ? verification.Summary : verification.ErrorMessage);

    private async Task EraseDatabaseAsync(BiometricDeviceInfo device)
    {
        if (!Confirm(device, T("Erase"), $"{T("ErasePrompt")}\n\n{ServiceNotice}\n{VendorNotice}")) return;
        var verification = await Task.Run(() => _ioctl.EraseDatabase(device));
        ReportResult(T("Erase"), EraseOutcome(verification), confirmed: false);
        await RefreshAfterOperationAsync();
        if (SelectedDevice is not null) UpdateChipDisplay(verification);
    }

    private async Task SoftResetAsync(BiometricDeviceInfo device)
    {
        SetNotice(Area.Sensor, "SoftTitle");
        await Task.Run(() => _ioctl.SoftResetSensor(device));
        await RefreshAfterOperationAsync();
        Feedback(Area.Sensor, "Restarted");
    }

    private async Task ResetOwnershipAsync(BiometricDeviceInfo device)
    {
        IsExpertConfirmed = false;
        ExpertConfirmText = string.Empty;
        if (!Confirm(device, T("Ownership"), $"{T("OwnerPrompt")}\n\n{ServiceNotice}\n{VendorNotice}")) return;
        await Task.Run(() => _ioctl.ResetOwnership(device));
        ReportResult(T("Ownership"), T("OwnerUnconfirmed"), false);
        await RefreshAfterOperationAsync();
    }

    private async Task DeleteFingerAsync(BiometricDeviceInfo device, EnrolledFingerItem item)
    {
        await Task.Run(() => _winBio.CheckFinger(device, item));
        using var user = WindowsIdentity.GetCurrent();
        if (!Confirm(device, T("DeleteFinger"),
            $"{F("DeletePrompt", user.Name, item.FingerName)}\n{T("Unit")} #{item.UnitId} · {T("Slot")} 0x{item.SubFactor:X2}")) return;
        await Task.Run(() => _winBio.CheckFinger(device, item, delete: true));
        Log(LogLevel.Info, T("DeleteSent"));
        await RefreshAfterOperationAsync();
        bool removed = _enrollmentsKnown && SelectedDevice?.WinBioUnitId == item.UnitId &&
            EnrolledFingers.All(i => i.SubFactor != item.SubFactor);
        ReportResult(T("DeleteFinger"), removed
            ? F("Removed", item.FingerName)
            : T("DeleteUnconfirmed"), removed);
    }

    private void ReportResult(string title, string message, bool confirmed)
    {
        Log(confirmed ? LogLevel.Success : LogLevel.Warning, message);
        MessageBox.Show(message, title, MessageBoxButton.OK,
            confirmed ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async Task RefreshAfterOperationAsync(bool driverChanged = false)
    {
        try
        {
            await RefreshAsync(driverChanged);
        }
        catch (Exception ex)
        {
            Log(LogLevel.Warning, ex.Message);
            Toast("RefreshError");
        }
    }

    public void CancelIdentify() => _identifyCts?.Cancel();

    private Task IdentifyAsync()
    {
        if (!IsIdle || SelectedDevice is not { } device) return Task.CompletedTask;
        var items = EnrolledFingers.ToArray();
        return RunIdentificationAsync(ct => Task.Run(() => _winBio.IdentifyFinger(device, items, ct)));
    }

    internal async Task RunIdentificationAsync(Func<CancellationToken, Task<IdentificationResult>> identify)
    {
        if (!IsIdle) return;
        using var cts = new CancellationTokenSource();
        _identifyCts = cts;
        _lastScan = null;
        _scanCanceled = false;
        IsIdentifying = true;
        IdentifyStatusText = T("Touch");
        try
        {
            var result = await identify(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            _lastScan = result;
            IdentifyStatusText = result.Message;
            Log(result.Matched ? LogLevel.Success : LogLevel.Warning, IdentifyStatusText);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            _scanCanceled = true;
            IdentifyStatusText = T("Canceled");
            Log(LogLevel.Info, IdentifyStatusText);
        }
        catch (Exception ex)
        {
            ClearEnrollments();
            IdentifyStatusText = $"{T("ScanError")} {ex.Message}";
            Log(LogLevel.Error, IdentifyStatusText);
        }
        finally
        {
            _identifyCts = null;
            IsIdentifying = false;
        }
    }

    private void OpenWindowsHello()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:signinoptions") { UseShellExecute = true });
            Log(LogLevel.Info, T("Opened"));
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"{T("OpenFailed")} {ex.Message}");
        }
    }

    private void CopyLog()
    {
        var sb = new StringBuilder();
        foreach (var entry in Logs)
            sb.AppendLine(entry.Formatted);
        try { Clipboard.SetText(sb.ToString()); }
        catch (Exception ex) { Log(LogLevel.Error, ex.Message); return; }
        Log(LogLevel.Info, T("Copied"));
    }

    private void SetBusy(bool busy, string message)
    {
        IsBusy = busy;
        BusyMessage = message;
    }

    private void Log(LogLevel level, string message)
    {
        var entry = new LogEntry { Level = level, Message = message };
        if (Application.Current?.Dispatcher?.CheckAccess() == true)
        {
            Logs.Add(entry);
        }
        else
        {
            Application.Current?.Dispatcher?.BeginInvoke(() => Logs.Add(entry));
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
