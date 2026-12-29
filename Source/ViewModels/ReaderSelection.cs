using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed record ReaderChoice(BiometricDeviceInfo Reader, string Content)
{
    public override string ToString() => Content;
}

public sealed partial class MainViewModel
{
    private bool _checkingPresence;
    private bool _refreshPending;
    private BiometricDeviceInfo? _unresolvedReader;
    private bool _closed;
    internal void StopPolling()
    {
        _closed = true;
        _driverSearchGeneration++;
    }
    public IReadOnlyList<ReaderChoice> Readers { get; private set; } = [];
    public bool MultipleReaders => Readers.Count > 1 || Readers.Count == 1 && !HasDevice;
    public ReaderChoice? CurrentReader
    {
        get => Readers.FirstOrDefault(choice => ReferenceEquals(choice.Reader, SelectedDevice));
        set
        {
            if (!IsIdle || value == null || value == CurrentReader || !Readers.Contains(value)) return;
            _ = RunAsync(() => RefreshAsync(false, value.Reader), Area.Refresh);
        }
    }

    internal static BiometricDeviceInfo? SelectReader(IReadOnlyList<BiometricDeviceInfo> readers,
        BiometricDeviceInfo? requested, bool driverChanged)
    {
        if (requested == null)
        {
            var first = readers.FirstOrDefault();
            return first != null && readers.Count(d => string.Equals(first.InstanceId, d.InstanceId,
                StringComparison.OrdinalIgnoreCase)) == 1 ? first : null;
        }
        // Never transfer an in-flight operation to another device, even one with the same name.
        var matches = readers.Where(d => driverChanged
            ? !string.IsNullOrWhiteSpace(requested.InstanceId) &&
                string.Equals(d.InstanceId, requested.InstanceId, StringComparison.OrdinalIgnoreCase)
            : DeviceDiscoveryService.SameReader(requested, d)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static ReaderChoice[] Choices(IReadOnlyList<BiometricDeviceInfo> readers) =>
        readers.Select((reader, index) => new ReaderChoice(reader,
            readers.Count(d => d.DisplayName == reader.DisplayName) == 1 ? reader.DisplayName :
                $"{index + 1}. {reader.DisplayName} ({reader.InstanceLabel})")).ToArray();

    private void SetReaders(IReadOnlyList<BiometricDeviceInfo> readers)
    {
        Readers = Choices(readers);
        foreach (var choice in Readers) choice.Reader.SelectionLabel = choice.Content;
        OnPropertyChanged(nameof(Readers));
        OnPropertyChanged(nameof(CurrentReader));
        OnPropertyChanged(nameof(MultipleReaders));
    }

    // Poll PnP only. Reopen WinBio on a topology change, never on each timer tick.
    internal async Task CheckReaderPresenceAsync()
    {
        if (_closed) return;
        if (_touchTest != null && SelectedDevice is { } target && SensorDevice.Status(target.InstanceId) == "SensorMissing")
            CancelScan(_touchTest);
        if (_checkingPresence || !IsIdle) return;
        _checkingPresence = true;
        var previous = Readers;
        try
        {
            var devices = await Task.Run(_discovery.EnumerateReaders);
            if (_closed || !IsIdle || previous != Readers) return;
            if (!_refreshPending && devices.Count == Readers.Count && devices.Zip(Readers)
                .All(pair => pair.First.InstanceId == pair.Second.Reader.InstanceId &&
                    pair.First.DevicePath == pair.Second.Reader.DevicePath &&
                    pair.First.DriverVersion == pair.Second.Reader.DriverVersion &&
                    pair.First.DriverInf == pair.Second.Reader.DriverInf &&
                    DeviceDiscoveryService.SameDriverIds(pair.First, pair.Second.Reader))) return;
            _refreshPending = false;
            var current = SelectReader(devices, SelectedDevice, false);
            if (SelectedDevice != null && current == null) ReaderUnavailable("Disconnected");
            if (devices.Count > 0) await RefreshAllAsync();
            else SetReaders([]);
        }
        catch (Exception ex) { LogChange("discovery", Journal.Error(ex), LogLevel.Warning); }
        finally { _checkingPresence = false; }
    }
}
