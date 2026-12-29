using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using BioKeyReset.Models;
using BioKeyReset.Services;

namespace BioKeyReset.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, string> _logged = new();
    private long _operationStart;
    private string? _operationName;
    private bool? _online;
    private string? _observedReader;
    private bool _checkingPresence;

    // SetupAPI only. Do not start WinBio, change the selected device or poll the storage counter.
    internal async Task CheckReaderPresenceAsync()
    {
        if (_checkingPresence || HasDevice || !IsIdle) return;
        _checkingPresence = true;
        try
        {
            var readers = await Task.Run(_discovery.EnumerateReaders);
            if (!HasDevice && IsIdle)
                ObserveReader(readers.FirstOrDefault()?.InstanceId);
        }
        catch (Exception ex) { LogChange("discovery", Journal.Error(ex), LogLevel.Warning); }
        finally { _checkingPresence = false; }
    }

    private void BeginOperation(string key)
    {
        _operationStart = Stopwatch.GetTimestamp();
        _operationName = T(key);
        Log(LogLevel.Info, _operationName);
    }

    private void Result(LogLevel level, string message)
    {
        Log(level, _operationStart == 0 ? message : Journal.Timed(message, _operationStart));
    }

    internal void LogChange(string field, string value, LogLevel level = LogLevel.Info)
    {
        if (_logged.TryGetValue(field, out string? previous) && previous == value) return;
        _logged[field] = value;
        Log(level, value);
    }

    private void LogSystem()
    {
        string Policy(HelloSetting setting) => setting.Value + (setting.Managed ? $" ({T("Managed")})" : "");
        LogChange("OS", $"{T("WindowsVersion")}: {WindowsEdition} ({RuntimeInformation.OSArchitecture})");
        LogChange("build", $"{T("Build")}: {Build}");
        LogChange("startup", $"{T("LogStartup")}: {ServiceStartup}");
        LogChange("biometrics", $"{T("Biometrics")}: {Policy(_hello.Biometrics)}");
        LogChange("logon", $"{T("Logon")}: {Policy(_hello.Logon)}");
        LogChange("essSupport", $"{T("EssSupport")}: {EssSupport}");
        LogChange("ess", $"ESS: {Policy(_hello.Ess)}");
    }

    internal void ObserveReader(string? instance)
    {
        if (string.Equals(_observedReader, instance, StringComparison.OrdinalIgnoreCase)) return;
        if (_observedReader != null)
        {
            Log(LogLevel.Warning, T("LogDisconnected"));
            ObserveWinBio(false);
        }
        _observedReader = instance;
        foreach (var key in new[] { "reader", "driver", "pnp", "unit", "maker", "model", "kind", "storage",
                     "processing", "matching", "encryption", "indicator", "guide", "count" })
            _logged.Remove(key);
        if (instance != null) Log(LogLevel.Info, T("LogConnected"));
    }

    internal void ObserveWinBio(bool online)
    {
        if (_online == online) return;
        if (!online || _online == false)
            Log(online ? LogLevel.Success : LogLevel.Warning, T(online ? "LogOnline" : "LogOffline"));
        _online = online;
    }

    internal void LogReader(BiometricDeviceInfo device)
    {
        string Safe(string value) => Journal.Field(value, AccountName, device);
        LogChange("reader", $"{T("Unit")}: {Safe(device.ModelFamily)} ({Safe(device.VidPid)})");
        string inf = Safe(device.DriverInf);
        LogChange("driver", $"{T("Driver")}: {Safe(device.DriverVersion)}" +
            (device.DriverDate is { } date ? $", {date:d}" : "") + (inf == "—" ? "" : $" ({inf})"));
    }

    private void LogSensor(BiometricDeviceInfo device)
    {
        LogChange("unit", F("LogUnit", UnitLabel, FirmwareLabel));
        LogChange("maker", $"{T("SensorMaker")}: {Journal.Field(SensorMaker, AccountName, device)}");
        LogChange("model", $"{T("Model")}: {Journal.Field(SensorName, AccountName, device)}");
        LogChange("kind", $"{T("SensorKind")}: {SensorKind}");
        LogChange("storage", $"{T("StorageBuiltIn")}: {BuiltInStorage}", LogLevel.Debug);
        LogChange("processing", $"{T("Processing")}: {Processing}", LogLevel.Debug);
        LogChange("matching", $"{T("Matching")}: {Matching}", LogLevel.Debug);
        LogChange("encryption", $"{T("LogEncryption")}: {Encryption}", LogLevel.Debug);
        LogChange("indicator", $"{T("Indicator")}: {Indicator}", LogLevel.Debug);
        LogChange("guide", $"{T("SampleCount")}: {Journal.Samples(_guide)}", LogLevel.Debug);
    }

    internal string LogText() => string.Join(Environment.NewLine, Logs.Select(entry => entry.Formatted));

    internal void CopyLog(Action<string> copy)
    {
        try { copy(LogText()); }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"{T("LogCopyFailed")}: {Journal.Error(ex)}");
            Toast("LogCopyFailed");
            return;
        }
        Toast("Copied", false);
    }

    private void Log(LogLevel level, string message)
    {
        var entry = new LogEntry { Level = level, Message = message.ReplaceLineEndings(Environment.NewLine) };
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Logs.Add(entry);
        else dispatcher.BeginInvoke(() => Logs.Add(entry));
    }
}
