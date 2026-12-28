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

public sealed class MainViewModel : INotifyPropertyChanged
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
    private string _wbioStatusText = "Unbekannt";
    private string _windowsHelloCountText = "—";
    private string _chipCountText = "—";
    private string _chipCountDetail = "Noch nicht abgefragt";
    private Brush _chipCountBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA8, 0xBC));
    private string _alertBannerText = string.Empty;
    private bool _showAlertBanner;
    private bool _isExpertConfirmed;
    private string _expertConfirmText = string.Empty;
    private string _identifyStatusText = string.Empty;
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

    public AppThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            if (SetField(ref _themeMode, value))
            {
                _settings.Theme = value;
                try { ThemeService.SaveSettings(_settings); }
                catch (Exception ex)
                {
                    Log(LogLevel.Warning, ex.Message);
                    MessageBox.Show("Design konnte nicht gespeichert werden.", "BioKey Reset",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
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
        AppThemeMode.Light => "Hell",
        AppThemeMode.Dark => "Dunkel",
        _ => $"System ({(ThemeService.IsSystemLightTheme() ? "Hell" : "Dunkel")})"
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
                OnPropertyChanged(nameof(SupportsSyna123));
                OnPropertyChanged(nameof(CompatibilityBadgeText));
                OnPropertyChanged(nameof(CompatibilityBadgeBrush));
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
                CommandManager.InvalidateRequerySuggested();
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
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string IdentifyButtonText => IsIdentifying ? "Test abbrechen" : "Finger testen";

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

    public string AlertBannerText
    {
        get => _alertBannerText;
        private set => SetField(ref _alertBannerText, value);
    }

    public bool ShowAlertBanner
    {
        get => _showAlertBanner;
        private set => SetField(ref _showAlertBanner, value);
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

    public string CompatibilityBadgeText => SelectedDevice switch
    {
        null => "Kein Gerät erkannt",
        { SupportsSyna123Ioctls: true } => "VeriMark IT · kensington-123",
        _ => "Nur WinBio-Standardmodus"
    };

    public Brush CompatibilityBadgeBrush => SelectedDevice switch
    {
        null => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
        { SupportsSyna123Ioctls: true } => new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
        _ => new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
    };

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

    public MainViewModel(AppSettings? settings = null, Action<AppThemeMode>? onThemeChanged = null)
    {
        _settings = settings ?? ThemeService.LoadSettings();
        _onThemeChanged = onThemeChanged;
        _themeMode = _settings.Theme;

        _winBio = new WinBioService(Log);
        _ioctl = new SynapticsIoctlService(_wbioController, Log);

        using var id = WindowsIdentity.GetCurrent();
        IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);

        RefreshCommand = new RelayCommand(async _ => await RefreshAllAsync(), _ => IsIdle);
        DeepCheckChipCommand = DeviceCommand("Stick-Speicher lesen", QueryChipCountAsync, () => CanUseVendor);
        EraseDatabaseCommand = DeviceCommand("Datenbank löschen", EraseDatabaseAsync, () => CanUseVendor);
        SoftResetCommand = DeviceCommand("Soft-Reset", SoftResetAsync, () => CanUseDevice);
        ResetOwnershipCommand = DeviceCommand("Ownership-Reset", ResetOwnershipAsync, () => CanRunOwnershipReset);
        DeleteFingerCommand = new RelayCommand(async p =>
        {
            if (p is EnrolledFingerItem item && SelectedDevice is { } device)
                await RunAsync("Fingerabdruck löschen", () => DeleteFingerAsync(device, item));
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
            ? $"BioKey Reset v{AppVersion} gestartet (Administratorrechte aktiv)."
            : $"BioKey Reset v{AppVersion} ohne Administratorrechte. Direkter Gerätezugriff gesperrt.");
    }

    public bool IsIdle => !IsBusy && !IsIdentifying;
    private bool CanUseDevice => IsIdle && IsAdmin && SelectedDevice is { InstanceId.Length: > 0, DevicePath.Length: > 0 };
    private bool CanUseVendor => CanUseDevice && SupportsSyna123;
    public bool HasIdentifyStatus => !string.IsNullOrEmpty(IdentifyStatusText);
    public string EmptyListText => _enrollmentsKnown
        ? "Keine Fingerabdrücke für das aktuelle Windows-Konto gefunden."
        : "Registrierungen nicht verfügbar. Bitte den Status in der Übersicht prüfen.";

    private ICommand DeviceCommand(string title, Func<BiometricDeviceInfo, Task> operation, Func<bool> enabled)
        => new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device)
                await RunAsync(title, () => operation(device));
        }, _ => enabled());

    private bool CanDelete(object? parameter) =>
        IsIdle && _enrollmentsKnown && parameter is EnrolledFingerItem item && EnrolledFingers.Contains(item) &&
        item.UnitId == SelectedDevice?.WinBioUnitId && item.IsCurrentUser && WinBioNative.IsFingerSlot(item.SubFactor);

    internal async Task RunAsync(string title, Func<Task> operation, bool notify = true)
    {
        if (!IsIdle) return;
        SetBusy(true, title + "…");
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            ClearEnrollments();
            ClearChip();
            WbioStatusText = _wbioController.GetStatus().text;
            ShowWarning($"{title} – {ex.Message}");
            if (notify)
                MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false, string.Empty);
        }
    }

    private void ShowWarning(string text)
    {
        AlertBannerText = text;
        ShowAlertBanner = true;
        Log(LogLevel.Warning, text);
    }

    private void ClearEnrollments()
    {
        _enrollmentsKnown = false;
        EnrolledFingers.Clear();
        WindowsHelloCountText = "—";
        IdentifyStatusText = string.Empty;
        OnPropertyChanged(nameof(EmptyListText));
    }

    private void ClearChip()
    {
        ChipCountText = "—";
        ChipCountDetail = "Noch nicht abgefragt";
        ChipCountBrush = Brushes.Gray;
    }

    public Task RefreshAllAsync() => RunAsync("Status aktualisieren", RefreshAsync, notify: false);

    private async Task RefreshAsync()
    {
        var previous = SelectedDevice;
        SelectedDevice = null;
        ClearEnrollments();
        ClearChip();
        IsExpertConfirmed = false;
        ExpertConfirmText = string.Empty;
        ShowAlertBanner = false;
        AlertBannerText = string.Empty;
        Devices.Clear();
        var readers = await Task.Run(_discovery.EnumerateReaders);
        foreach (var reader in readers) Devices.Add(reader);
        var status = _wbioController.GetStatus();
        WbioStatusText = status.text;
        var device = previous is null ? readers.FirstOrDefault()
            : readers.SingleOrDefault(d => DeviceDiscoveryService.SameReader(previous, d));
        if (device is null)
        {
            ShowWarning(readers.Count == 0 ? "Kein Fingerabdruckleser angeschlossen."
                : "Bisheriges Gerät nicht verfügbar. Status erneut aktualisieren, um ein anderes Gerät zu laden.");
            return;
        }

        SelectedDevice = device;
        Log(LogLevel.Info, device.DiagnosticSummary);
        if (!SupportsSyna123) ChipCountDetail = "Nur für VeriMark IT (kensington-123)";
        if (!status.ok || status.state != AdvApi32Native.SERVICE_RUNNING)
        {
            ShowWarning($"WbioSrvc – {status.text}. Windows Hello nicht verfügbar.");
            return;
        }

        var (unit, databases) = await Task.Run(() =>
            (WinBioService.MatchUnit(device.InstanceId, _winBio.EnumUnits()), _winBio.EnumDatabases()));
        foreach (var db in databases)
        {
            if (db.DatabaseId == new Guid("625AC644-29F2-4D93-B26B-96E97C4C35B1") ||
                db.DatabaseId == new Guid("11CF5CC2-432D-4A2D-968D-B85FC3D163AB"))
                Log(LogLevel.Debug, $"WinBio DB {db.DatabaseId}: Attr=0x{db.Attributes:X}, lokale .DAT vorhanden={db.FileExists}");
        }
        if (unit is null)
        {
            ShowWarning("Keine eindeutige WinBio-Zuordnung für dieses Gerät.");
            return;
        }

        device.WinBioUnitId = unit.Value.UnitId;
        device.FirmwareVersion = unit.Value.FirmwareVersion.ToString();
        Log(LogLevel.Debug, $"WinBio Unit #{unit.Value.UnitId}, Firmware {device.FirmwareVersion}.");
        var items = await Task.Run(() => _winBio.EnumCurrentUserEnrollments(device));
        foreach (var item in items) EnrolledFingers.Add(item);
        _enrollmentsKnown = true;
        WindowsHelloCountText = items.Count.ToString();
        OnPropertyChanged(nameof(EmptyListText));
        Log(LogLevel.Info, $"Windows Hello – aktuelles Konto: {items.Count} Fingerabdrücke.");
    }

    internal void UpdateChipDisplay(ChipCountResult chip)
    {
        ClearChip();
        if (!chip.Success)
        {
            ChipCountText = "Fehler";
            ChipCountDetail = chip.ErrorMessage;
            Log(LogLevel.Warning, chip.ErrorMessage);
        }
        else if (chip.RecordCount is int count)
        {
            ChipCountText = $"{count} / 10";
            ChipCountDetail = "Alle Konten und Computer";
        }
        else
        {
            ChipCountText = "Unbekannt";
            ChipCountDetail = $"{chip.Summary} · HEX: {chip.RawHex}";
        }
    }

    private static bool Confirm(BiometricDeviceInfo device, string title, string message)
        => MessageBox.Show($"{device.DisplayName}\n{device.InstanceId}\nTreiber {device.DriverVersion}\n\n{message}",
            title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    private const string ServiceNotice = "Der direkte Zugriff unterbricht bei laufendem WbioSrvc vorübergehend Windows Hello.";
    private const string VendorNotice = "Das Antwortformat dieses Treibers ist nicht bestätigt. Das Ergebnis lässt sich nicht sicher prüfen.";

    private async Task QueryChipCountAsync(BiometricDeviceInfo device)
    {
        if (!Confirm(device, "Stick-Speicher lesen", $"{ServiceNotice}\n\nRohdaten jetzt lesen?")) return;
        ClearChip();
        var chip = await Task.Run(() => _ioctl.GetAllRecordsCount(device));
        await RefreshAfterOperationAsync();
        if (SelectedDevice is not null) UpdateChipDisplay(chip);
    }

    internal static (bool confirmed, string message) EraseOutcome(ChipCountResult verification) =>
        verification switch
        {
            { Success: true, RecordCount: 0 } => (true, "Löschung bestätigt. Keine Einträge im Stick-Speicher."),
            { Success: true, RecordCount: > 0 } => (false, $"Löschung nicht bestätigt. Noch {verification.RecordCount} Einträge vorhanden."),
            _ => (false, "Löschbefehl übertragen. Löschung nicht bestätigt. " +
                (verification.Success ? verification.Summary : verification.ErrorMessage))
        };

    private async Task EraseDatabaseAsync(BiometricDeviceInfo device)
    {
        if (!Confirm(device, "Datenbank löschen", $"Alle Fingerabdrücke auf diesem Gerät unwiderruflich löschen? " +
            $"Das betrifft auch andere Konten und Computer.\n\n{ServiceNotice}\n{VendorNotice}")) return;
        var verification = await Task.Run(() => _ioctl.EraseDatabase(device));
        var (confirmed, message) = EraseOutcome(verification);
        ReportResult("Datenbank löschen", message, confirmed);
        await RefreshAfterOperationAsync();
        if (SelectedDevice is not null) UpdateChipDisplay(verification);
    }

    private async Task SoftResetAsync(BiometricDeviceInfo device)
    {
        if (!Confirm(device, "Soft-Reset", $"{ServiceNotice}\n\nSensor neu initialisieren?")) return;
        await Task.Run(() => _ioctl.SoftResetSensor(device));
        ReportResult("Soft-Reset", "Der Treiber hat den Soft-Reset bestätigt.", true);
        await RefreshAfterOperationAsync();
    }

    private async Task ResetOwnershipAsync(BiometricDeviceInfo device)
    {
        IsExpertConfirmed = false;
        ExpertConfirmText = string.Empty;
        if (!Confirm(device, "Ownership-Reset", "Ownership und Pairing zurücksetzen? " +
            $"Das Hardware-Kontingent kann begrenzt sein.\n\n{ServiceNotice}\n{VendorNotice}")) return;
        await Task.Run(() => _ioctl.ResetOwnership(device));
        ReportResult("Ownership-Reset", "Befehl übertragen. Ownership-Reset nicht bestätigt.", false);
        await RefreshAfterOperationAsync();
    }

    private async Task DeleteFingerAsync(BiometricDeviceInfo device, EnrolledFingerItem item)
    {
        await Task.Run(() => _winBio.CheckFinger(device, item));
        using var user = WindowsIdentity.GetCurrent();
        if (!Confirm(device, "Fingerabdruck löschen",
            $"{user.Name} – „{item.FingerName}“ (Unit #{item.UnitId}, Slot 0x{item.SubFactor:X2}) wirklich löschen?")) return;
        await Task.Run(() => _winBio.CheckFinger(device, item, delete: true));
        Log(LogLevel.Info, "WinBioDeleteTemplate hat den Löschbefehl angenommen.");
        await RefreshAfterOperationAsync();
        bool removed = _enrollmentsKnown && SelectedDevice?.WinBioUnitId == item.UnitId &&
            EnrolledFingers.All(i => i.SubFactor != item.SubFactor);
        ReportResult("Fingerabdruck löschen", removed
            ? $"{item.FingerName} ist für dieses Konto nicht mehr registriert."
            : "Löschung nicht bestätigt. Bitte den Status prüfen.", removed);
    }

    private void ReportResult(string title, string message, bool confirmed)
    {
        Log(confirmed ? LogLevel.Success : LogLevel.Warning, message);
        MessageBox.Show(message, title, MessageBoxButton.OK,
            confirmed ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async Task RefreshAfterOperationAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ShowWarning($"Status nach dem Vorgang nicht verfügbar. {ex.Message}");
        }
    }

    public void CancelIdentify() => _identifyCts?.Cancel();

    private Task IdentifyAsync()
    {
        if (!IsIdle || SelectedDevice is not { } device) return Task.CompletedTask;
        var items = EnrolledFingers.ToArray();
        return RunIdentificationAsync(ct => Task.Run(() => _winBio.IdentifyFinger(device, items, ct)));
    }

    internal async Task RunIdentificationAsync(Func<CancellationToken, Task<(bool matched, string message)>> identify)
    {
        if (!IsIdle) return;
        using var cts = new CancellationTokenSource();
        _identifyCts = cts;
        IsIdentifying = true;
        IdentifyStatusText = "Lege jetzt einen Finger auf den Sensor…";
        try
        {
            var result = await identify(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            IdentifyStatusText = result.message;
            Log(result.matched ? LogLevel.Success : LogLevel.Warning, result.message);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            IdentifyStatusText = "Finger-Test abgebrochen.";
            Log(LogLevel.Info, IdentifyStatusText);
        }
        catch (Exception ex)
        {
            ClearEnrollments();
            IdentifyStatusText = $"Finger-Test fehlgeschlagen. {ex.Message}";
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
            Log(LogLevel.Info, "Windows-Hello-Anmeldeoptionen geöffnet.");
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Konnte Windows-Einstellungen nicht öffnen: {ex.Message}");
        }
    }

    private void CopyLog()
    {
        var sb = new StringBuilder();
        foreach (var entry in Logs)
            sb.AppendLine(entry.Formatted);
        try { Clipboard.SetText(sb.ToString()); }
        catch (Exception ex) { Log(LogLevel.Error, ex.Message); return; }
        Log(LogLevel.Info, "Diagnose-Protokoll in die Zwischenablage kopiert.");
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
