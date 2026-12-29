using System.Collections.ObjectModel;
using System.Windows.Input;
using BioKeyReset.Models;
using BioKeyReset.Services;

namespace BioKeyReset.ViewModels;

public sealed partial class MainViewModel
{
    private readonly DriverUpdateService _driverUpdates = new();
    private bool _checkingDrivers;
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
            var detail = Offer.MissingTerms ? T("TermsMissing") : Offer.Interactive ? T("Interactive") :
                _driverStatusKey == "PartialOffers" ? T("PartialOffers") : "";
            if (!IsAdmin && detail.Length == 0) detail = T("NeedsAdmin");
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

    private void ClearOffers()
    {
        Offer = null;
        DriverOffers.Clear();
        if (!_checkingDrivers && _operation != Area.Driver) SetDriverStatus(null);
        else DriverChanged();
    }

    private void DriverResult(string key, bool error)
    {
        SetDriverStatus(key);
        if (!HasDevice && ShowToast && ToastWarning) return;
        if ((!IsOverviewPage && !IsResetPage) || !HasDevice || !(InView?.Invoke(Area.Driver) ?? true))
            Toast(Offer?.MissingTerms == true ? "TermsMissing" : key, error || Offer?.MissingTerms == true);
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
        }, p => CanUseDevice && !_checkingDrivers && p is DriverOffer { Interactive: false, MissingTerms: false } offer &&
            DriverOffers.Contains(offer));
    }

    private async Task CheckDriversAsync(BiometricDeviceInfo device)
    {
        // The search can overlap other operations, so it has its own clock.
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Log(LogLevel.Info, $"Windows Update: {T("Checking")} ({Journal.Field(device.DriverVersion, AccountName, device)})");
        _checkingDrivers = true;
        CommandManager.InvalidateRequerySuggested();
        ClearOffers();
        SetDriverStatus("Checking");
        try
        {
            // A scan may take minutes. Do not lock the window or the biometric service.
            var result = await SearchWithRetryAsync(
                () => Task.Run(() => _driverUpdates.Search(device)),
                () => ReferenceEquals(device, SelectedDevice),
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
            if (ex.Message == T("ReaderChanged")) ReaderUnavailable("ReaderChanged");
            else DriverResult("SearchFailed", true);
        }
        finally
        {
            _checkingDrivers = false;
            if (!ReferenceEquals(device, SelectedDevice)) _driverStatusKey = null;
            DriverChanged();
        }

        bool SearchSuperseded()
        {
            if (ReferenceEquals(device, SelectedDevice)) return false;
            Log(LogLevel.Warning, Journal.Timed($"Windows Update: {T("OperationCanceled")}", start));
            return true;
        }
    }

    internal static async Task<DriverSearchResult> SearchWithRetryAsync(
        Func<Task<DriverSearchResult>> search, Func<bool> isCurrent, Action<DriverSearchResult> retrying)
    {
        var first = await search();
        if (!first.Partial || first.Offers.Length > 0 || !isCurrent()) return first;
        retrying(first);
        return await search();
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
        if (!ConfirmationDialog.Install(device, offer) || !ReferenceEquals(device, SelectedDevice) ||
            !InstallDriverCommand.CanExecute(offer)) return;
        await RunAsync(async () =>
        {
            ClearOffers();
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
                bool reboot = await Task.Run(() => _driverUpdates.Install(device, offer,
                    ((IProgress<string>)progress).Report));
                key = reboot ? "Reboot" : "Installed";
            }
            catch (Exception ex)
            {
                failed = true;
                Log(LogLevel.Error, Journal.Error(ex));
                string[] reasons = ["OfferChanged", "InstallerBusy", "DownloadFailed", "TermsMissing", "ReaderChanged"];
                key = reasons.FirstOrDefault(k => ex.Message.StartsWith(T(k), StringComparison.Ordinal)) ?? "InstallFailed";
            }
            await RefreshAfterOperationAsync(driverChanged: !failed);
            Result(failed ? LogLevel.Error : LogLevel.Success, T(key));
            DriverResult(key, failed || key == "Reboot");
        }, area: Area.Driver);
    }
}
