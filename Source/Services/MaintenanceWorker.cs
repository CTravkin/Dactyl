using Dactyl.Models;
using Dactyl.Native;
using Dactyl.ViewModels;

namespace Dactyl.Services;

// The elevated process never opens the user's settings, enrollment UI or fingerprint list.
// Only use paths and driver identities obtained again from Windows in this process.
internal static class MaintenanceWorker
{
    internal static BiometricDeviceInfo ResolveReader(MaintenanceRequest request, List<BiometricDeviceInfo> readers)
    {
        var expected = request.Reader ?? throw new ReaderChangedFailure();
        var device = MainViewModel.SelectReader(readers, expected, false) ?? throw new ReaderChangedFailure();
        if (request.Action == MaintenanceAction.InstallDriver && !DeviceDiscoveryService.SameDriverIds(expected, device))
            throw new ReaderChangedFailure();
        return device;
    }

    internal static async Task<MaintenanceReply> ExecuteAsync(MaintenanceRequest request,
        Action<string> progress, CancellationToken lifetime)
    {
        var messages = new List<string>();
        void Log(LogLevel level, string message) => messages.Add(message);
        var service = new WbioServiceController();
        var io = new SynapticsIoctlService(service, Log);
        var discovery = new DeviceDiscoveryService();
        var action = request.Action;
        async Task<MaintenanceReply> Execute()
        {
            lifetime.ThrowIfCancellationRequested();
            if (action is MaintenanceAction.StartService or MaintenanceAction.RestartService)
            {
                bool restart = action == MaintenanceAction.RestartService;
                await Task.Run(() => service.StartOrRestart(restart ? AdvApi32Native.SERVICE_RUNNING :
                    AdvApi32Native.SERVICE_STOPPED, messages.Add));
                return new();
            }
            var device = ResolveReader(request, await Task.Run(discovery.EnumerateReaders));
            lifetime.ThrowIfCancellationRequested();
            if (action == MaintenanceAction.RestartSensor)
            {
                var restart = SensorDevice.RestartAsync(device, () => progress("SensorTimeout"));
                try
                {
                    // PnPUtil may legitimately outlive the pipe's inactivity limit.
                    while (!restart.IsCompleted && !lifetime.IsCancellationRequested)
                    {
                        await Task.WhenAny(restart, Task.Delay(TimeSpan.FromSeconds(30), lifetime));
                        if (!restart.IsCompleted && !lifetime.IsCancellationRequested) progress("");
                    }
                }
                finally { await restart; }
                return new();
            }
            if (action == MaintenanceAction.InstallDriver)
            {
                var driver = new DriverUpdateService();
                var offer = request.Offer ?? throw new InvalidOperationException(T("OfferChanged"));
                // Install rechecks the exact offer, terms, target IDs and exclusivity before any action.
                return new(Reboot: await Task.Run(() => driver.Install(device, offer, progress)));
            }
            switch (action)
            {
                case MaintenanceAction.Read:
                case MaintenanceAction.ReadCounter:
                    var result = await Task.Run(() => io.ReadScanner(device, action == MaintenanceAction.ReadCounter));
                    return new(result.Sensor, result.Count);
                case MaintenanceAction.IndicatorOn:
                case MaintenanceAction.IndicatorOff:
                    var reading = await Task.Run(() => io.SetIndicator(device, action == MaintenanceAction.IndicatorOn));
                    DeviceDiscoveryService.RequirePresent(device);
                    return new(reading);
                case MaintenanceAction.Erase:
                    return new(Count: await Task.Run(() => io.EraseDatabase(device)));
                case MaintenanceAction.ResetOwner:
                    await Task.Run(() => io.ResetOwnership(device));
                    return new();
                default: throw new InvalidOperationException();
            }
        }

        try
        {
            Strings.Apply(request.Language);
            var response = await Execute();
            return response with { Messages = messages.ToArray() };
        }
        catch (Exception ex)
        {
            string[] driverErrors = ["OfferChanged", "InstallerBusy", "DownloadFailed", "TermsMissing",
                "AmbiguousTarget", "InstallFailed"];
            string error = driverErrors.Select(T).FirstOrDefault(m => ex.Message.StartsWith(m, StringComparison.Ordinal))
                ?? Journal.Error(ex);
            return new(Error: error, Uncertain: ex is MaintenanceFailure, Messages: messages.ToArray());
        }
    }
}
