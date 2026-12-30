using System.Collections.ObjectModel;
using System.Windows.Input;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed partial class MainViewModel
{
    private readonly DriverUpdateService _driverUpdates = new();
    private bool _checkingDrivers;
    private long _driverSearchGeneration;
    private string? _driverStatusKey;
    private DriverOffer? _offer;

    public ICommand CheckDriversCommand { get; private set; } = null!;
    public ICommand InstallDriverCommand { get; private set; } = null!;
    public ObservableCollection<DriverOffer> DriverOffers { get; } = new();
    public DriverOffer? Offer
    {
        get => _offer;
        set
        {
            if (SetField(ref _offer, value)) DriverChanged();
        }
    }

    public bool DriverWorking => _checkingDrivers || _operation == Area.Driver;
    public bool MultipleOffers => DriverOffers.Count > 1;
    public bool CanShowCheck => !CanShowInstall;
    public bool CanShowInstall => Offer != null && Features.CanInstall && !DriverWorking;
    public bool HasDriverStatus => DriverStatus.Length > 0;
    public string DriverAction => DriverWorking && _driverStatusKey != null ? T(_driverStatusKey) : T("CheckUpdates");
    public string DriverStatus
    {
        get
        {
            if (DriverWorking || _driverStatusKey == null) return "";
            if (Offer == null) return T(_driverStatusKey);
            var detail = Offer.AmbiguousTarget ? T("AmbiguousTarget") :
                Offer.MissingTerms ? T("TermsMissing") : Offer.Interactive ? T("Interactive") :
                _driverStatusKey == "PartialOffers" ? T("PartialOffers") : "";
            if (!CanRequestMaintenance && detail.Length == 0) detail = T("NeedsAdmin");
            if (MultipleOffers) return detail;
            return detail == "" ? Offer.Label : Offer.Label + Environment.NewLine + detail;
        }
    }

    private void DriverChanged()
    {
        if (IsIdle) UpdateFeatures();
        foreach (string property in new[] { nameof(DriverStatus), nameof(HasDriverStatus), nameof(DriverWorking),
            nameof(DriverAction), nameof(CanShowCheck), nameof(CanShowInstall), nameof(MultipleOffers) }) OnPropertyChanged(property);
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetDriverStatus(string? key)
    {
        _driverStatusKey = key;
        DriverChanged();
    }

    internal void ShowUnconfirmedDriver(MaintenanceFailure error)
    {
        ClearOffers();
        ClearChip();
        ClearEnrollments();
        Log(LogLevel.Warning, Journal.Error(error));
        Result(LogLevel.Warning, T("InstallUnconfirmed"));
        DriverResult("InstallUnconfirmed", true);
    }

    private void ClearOffers()
    {
        _driverSearchGeneration++;
        Offer = null;
        DriverOffers.Clear();
        if (_operation != Area.Driver) SetDriverStatus(null);
        else DriverChanged();
    }

    private void DriverResult(string key, bool error)
    {
        SetDriverStatus(key);
        if (!HasDevice && ShowToast && ToastWarning) return;
        if ((!IsOverviewPage && !IsResetPage) || !HasDevice || !(InView?.Invoke(Area.Driver) ?? true))
        {
            string? reason = Offer?.AmbiguousTarget == true ? "AmbiguousTarget" : Offer?.MissingTerms == true ? "TermsMissing" : null;
            Toast(reason ?? key, error || reason != null);
        }
    }

    private void InitializeDriverCommands()
    {
        CheckDriversCommand = new RelayCommand(async _ =>
        {
            if (SelectedDevice is { } device) await CheckDriversAsync(device);
        }, _ => IsIdle && !_checkingDrivers && Features.CanSearch);

        InstallDriverCommand = new RelayCommand(async p =>
        {
            if (p is DriverOffer offer && SelectedDevice is { } device)
                await InstallDriverAsync(device, offer);
        }, p => CanUseDevice && CanRequestMaintenance && !_checkingDrivers && Features.CanSearch &&
            p is DriverOffer { Interactive: false, MissingTerms: false, AmbiguousTarget: false } offer &&
            ReferenceEquals(offer, Offer) && DriverOffers.Any(item => ReferenceEquals(item, offer)));
    }

    private async Task CheckDriversAsync(BiometricDeviceInfo device)
    {
        // The search can overlap other operations, so it has its own clock.
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Log(LogLevel.Info, $"Windows Update: {T("Checking")} ({Journal.Field(device.DriverVersion, AccountName, device)})");
        _checkingDrivers = true;
        CommandManager.InvalidateRequerySuggested();
        ClearOffers();
        long generation = _driverSearchGeneration;
        SetDriverStatus("Checking");
        try
        {
            // A scan may take minutes. Do not lock the window or the biometric service.
            var result = await SearchWithRetryAsync(
                () => Task.Run(() => _driverUpdates.Search(device)),
                IsCurrent,
                first =>
                {
                    Log(LogLevel.Warning, SearchSummary(first));
                    Log(LogLevel.Info, $"Windows Update: {T("RetrySearch")}");
                    SetDriverStatus("RetrySearch");
                });
            if (SearchSuperseded()) return;
            foreach (var offer in result.Offers) DriverOffers.Add(offer);
            Offer = DriverOffers.FirstOrDefault();
            DriverResult(result.StatusKey, result.Partial);
            LogSearch(result, start);
        }
        catch (Exception ex)
        {
            if (SearchSuperseded()) return;
            Log(LogLevel.Error, Journal.Timed($"{T("SearchFailed")}: {Journal.Error(ex)}", start));
            if (ex is ReaderChangedFailure) ReaderUnavailable("ReaderChanged");
            else DriverResult("SearchFailed", true);
        }
        finally
        {
            _checkingDrivers = false;
            if (!IsCurrent()) _driverStatusKey = null;
            if (!_closed) DriverChanged();
        }

        bool SearchSuperseded()
        {
            if (IsCurrent()) return false;
            if (!_closed) Log(LogLevel.Warning, Journal.Timed($"Windows Update: {T("OperationCanceled")}", start));
            return true;
        }

        bool IsCurrent() => IsCurrentDriverSearch(device, SelectedDevice, generation, _driverSearchGeneration) &&
            System.Windows.Application.Current?.Dispatcher.HasShutdownStarted != true;
    }

    internal static bool IsCurrentDriverSearch(BiometricDeviceInfo reader, BiometricDeviceInfo? currentReader,
        long generation, long currentGeneration) => generation == currentGeneration && ReferenceEquals(reader, currentReader);

    internal static async Task<DriverSearchResult> SearchWithRetryAsync(
        Func<Task<DriverSearchResult>> search, Func<bool> isCurrent, Action<DriverSearchResult> retrying)
    {
        var first = await search();
        if (!first.Retryable || first.Offers.Length > 0 || !isCurrent()) return first;
        retrying(first);
        return isCurrent() ? await search() : first;
    }

    private static string SearchSummary(DriverSearchResult result)
    {
        var code = result.Warning is int hr ? $" (0x{hr:X8})" : "";
        return T(result.StatusKey) + code;
    }

    internal void LogSearch(DriverSearchResult result, long start)
    {
        Log(result.Partial ? LogLevel.Warning : LogLevel.Success, Journal.Timed(SearchSummary(result), start));
        foreach (var offer in result.Offers)
        {
            var version = offer.Version ?? T("Unknown");
            var date = offer.Date is { } day ? $", {day:d}" : "";
            Log(LogLevel.Info, $"Windows Update: {version}{date}");
        }
    }

    private async Task InstallDriverAsync(BiometricDeviceInfo device, DriverOffer offer)
    {
        long generation = _driverSearchGeneration;
        if (!ConfirmationDialog.Install(device, offer) ||
            !IsCurrentDriverSearch(device, SelectedDevice, generation, _driverSearchGeneration) ||
            !InstallDriverCommand.CanExecute(offer)) return;
        await RunAsync(async () =>
        {
            SetDriverStatus("Checking");
            var progress = new Progress<string>(key =>
            {
                if (_operation != Area.Driver) return;
                SetDriverStatus(key);
                Log(LogLevel.Info, $"Windows Update: {T(key)} ({offer.Version ?? T("Unknown")})");
            });
            string key;
            bool failed = false;
            try
            {
                bool reboot = IsAdmin ? await Task.Run(() => _driverUpdates.Install(device, offer,
                    ((IProgress<string>)progress).Report)) :
                    (await MaintainAsync(MaintenanceAction.InstallDriver, device, offer,
                        ((IProgress<string>)progress).Report)).Reboot;
                key = reboot ? "Reboot" : "Installed";
            }
            catch (OperationCanceledException)
            {
                SetDriverStatus("OperationCanceled");
                throw;
            }
            catch (MaintenanceFailure ex)
            {
                // The worker may still be installing the driver. Invalidate stale offers and
                // readings without querying WinBio or assuming the old driver is still present.
                ShowUnconfirmedDriver(ex);
                return;
            }
            catch (Exception ex)
            {
                failed = true;
                Log(LogLevel.Error, Journal.Error(ex));
                string[] reasons = ["OfferChanged", "InstallerBusy", "DownloadFailed", "TermsMissing", "ReaderChanged",
                    "AmbiguousTarget", "MaintenanceBusy", "ServiceChanged"];
                key = reasons.FirstOrDefault(k => ex.Message.StartsWith(T(k), StringComparison.Ordinal)) ?? "InstallFailed";
            }
            ClearOffers();
            await RefreshAfterOperationAsync(driverChanged: !failed);
            Result(failed ? LogLevel.Error : LogLevel.Success, T(key));
            DriverResult(key, failed || key == "Reboot");
        }, area: Area.Driver);
    }
}
