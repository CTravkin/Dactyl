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
    public bool CanShowInstall => Offer != null && !DriverWorking;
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
            if (MultipleOffers) return detail;
            return detail == "" ? Offer.Label : Offer.Label + Environment.NewLine + detail;
        }
    }

    private void DriverChanged()
    {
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
        }, _ => IsIdle && !_checkingDrivers && SelectedDevice is { HardwareIds.Length: > 0 });

        InstallDriverCommand = new RelayCommand(async p =>
        {
            if (p is DriverOffer offer && SelectedDevice is { } device)
                await InstallDriverAsync(device, offer);
        }, p => CanUseDevice && !_checkingDrivers && p is DriverOffer { Interactive: false, MissingTerms: false } offer &&
            DriverOffers.Contains(offer));
    }

    private async Task CheckDriversAsync(BiometricDeviceInfo device)
    {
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
                    LogPartialSearch(first);
                    SetDriverStatus("RetrySearch");
                });
            if (!ReferenceEquals(device, SelectedDevice)) return;
            foreach (var offer in result.Offers) DriverOffers.Add(offer);
            Offer = DriverOffers.FirstOrDefault();
            DriverResult(result.StatusKey, result.Partial);
            if (result.Partial) LogPartialSearch(result);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(device, SelectedDevice)) return;
            Log(LogLevel.Warning, $"{T("SearchFailed")} (0x{ex.HResult:X8})");
            if (ex.Message == T("ReaderChanged")) OverviewFailure(Area.Driver, ex);
            else DriverResult("SearchFailed", true);
        }
        finally
        {
            _checkingDrivers = false;
            if (!ReferenceEquals(device, SelectedDevice)) _driverStatusKey = null;
            DriverChanged();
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

    private void LogPartialSearch(DriverSearchResult result)
    {
        var code = result.Warning is int hr ? $" (0x{hr:X8})" : "";
        Log(LogLevel.Warning, T(result.StatusKey) + code);
    }

    private async Task InstallDriverAsync(BiometricDeviceInfo device, DriverOffer offer)
    {
        if (!ConfirmationDialog.Install(device, offer)) return;
        await RunAsync(T("InstallDriver"), async () =>
        {
            ClearOffers();
            SetDriverStatus("Checking");
            var progress = new Progress<string>(key =>
            {
                if (_operation == Area.Driver) SetDriverStatus(key);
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
                Log(LogLevel.Error, ex.Message);
                string[] reasons = ["OfferChanged", "InstallerBusy", "DownloadFailed", "TermsMissing", "ReaderChanged"];
                key = reasons.FirstOrDefault(k => ex.Message.StartsWith(T(k), StringComparison.Ordinal)) ?? "InstallFailed";
            }
            await RefreshAfterOperationAsync(driverChanged: !failed);
            Log(failed ? LogLevel.Warning : LogLevel.Success, T(key));
            DriverResult(key, failed || key == "Reboot");
        }, area: Area.Driver);
    }
}
