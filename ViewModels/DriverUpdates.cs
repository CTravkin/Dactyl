using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using BioKeyReset.Models;
using BioKeyReset.Services;

namespace BioKeyReset.ViewModels;

public sealed partial class MainViewModel
{
    private readonly DriverUpdateService _driverUpdates = new();
    private bool _checkingDrivers;
    private string? _driverStatusKey;
    private string _driverError = "";

    public ICommand CheckDriversCommand { get; private set; } = null!;
    public ICommand InstallDriverCommand { get; private set; } = null!;
    public ObservableCollection<DriverOffer> DriverOffers { get; } = new();
    public bool HasDriverStatus => _driverStatusKey != null;
    public string DriverStatus => _driverStatusKey == null ? "" : T(_driverStatusKey) + _driverError;

    private void SetDriverStatus(string? key, string error = "")
    {
        _driverStatusKey = key;
        _driverError = error;
        OnPropertyChanged(nameof(DriverStatus));
        OnPropertyChanged(nameof(HasDriverStatus));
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
        }, p => CanUseDevice && !_checkingDrivers && p is DriverOffer { Interactive: false } offer &&
            DriverOffers.Contains(offer));
    }

    private async Task CheckDriversAsync(BiometricDeviceInfo device)
    {
        _checkingDrivers = true;
        CommandManager.InvalidateRequerySuggested();
        DriverOffers.Clear();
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
            SetDriverStatus(result.StatusKey);
            if (result.Partial) LogPartialSearch(result);
        }
        catch (Exception ex)
        {
            if (!ReferenceEquals(device, SelectedDevice)) return;
            SetDriverStatus("SearchFailed", $" (0x{ex.HResult:X8})");
            Log(LogLevel.Warning, DriverStatus);
        }
        finally
        {
            _checkingDrivers = false;
            CommandManager.InvalidateRequerySuggested();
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
        var prompt = $"{offer.Description}\n\n{T("InstallPrompt")}";
        if (offer.Terms.Length > 0) prompt += $"\n\n{T("AcceptTerms")}\n\n{offer.Terms}";
        if (!Confirm(device, T("InstallDriver"), prompt)) return;
        await RunAsync(T("InstallDriver"), async () =>
        {
            DriverOffers.Clear();
            SetDriverStatus(null);
            bool reboot;
            try { reboot = await Task.Run(() => _driverUpdates.Install(device, offer)); }
            catch (Exception ex)
            {
                await RefreshAfterOperationAsync();
                var detail = ex is InvalidOperationException ? ex.Message : $"0x{ex.HResult:X8}";
                ReportResult(T("InstallDriver"), $"{T("InstallFailed")} {detail}", false);
                return;
            }

            await RefreshAfterOperationAsync(driverChanged: true);
            ReportResult(T("InstallDriver"), T(reboot ? "Reboot" : "Installed"), true);
        });
    }
}
