using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, object> _logged = new();
    private long _operationStart;
    private string? _operationName;
    private bool? _online;
    private string? _observedReader;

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

    // A translated label can change without a new observation of the underlying state.
    internal void LogChange(string field, string value, LogLevel level = LogLevel.Info, object? state = null)
    {
        state ??= value;
        if (_logged.TryGetValue(field, out var previous) && Equals(previous, state)) return;
        _logged[field] = state;
        Log(level, value);
    }

    private void LogSystem()
    {
        string Policy(HelloSetting setting) => setting.Value + (setting.Managed ? $" ({T("Managed")})" : "");
        LogChange("OS", $"{T("WindowsVersion")}: {WindowsEdition} ({RuntimeInformation.OSArchitecture})", state: WindowsEdition);
        LogChange("build", $"{T("Build")}: {Build}", state: Build);
        LogChange("startup", $"{T("LogStartup")}: {ServiceStartup}", state: _hello.Startup ?? "");
        LogChange("biometrics", $"{T("Biometrics")}: {Policy(_hello.Biometrics)}", state: _hello.Biometrics);
        LogChange("logon", $"{T("Logon")}: {Policy(_hello.Logon)}", state: _hello.Logon);
        LogChange("essSupport", $"{T("EssSupport")}: {EssSupport}", state: _hello.EssCapable.ToString());
        LogChange("ess", $"ESS: {Policy(_hello.Ess)}", state: _hello.Ess);
    }

    internal void ObserveReader(string? instance)
    {
        if (string.Equals(_observedReader, instance, StringComparison.OrdinalIgnoreCase)) return;
        bool switched = _observedReader != null && instance != null;
        if (switched) _online = null;
        else if (_observedReader != null)
        {
            Log(LogLevel.Warning, T("LogDisconnected"));
            ObserveWinBio(false);
        }
        _observedReader = instance;
        foreach (var key in new[] { "reader", "driver", "pnp", "unit", "maker", "model", "kind", "storage",
                     "processing", "matching", "encryption", "indicator", "wbdi", "guide", "count" })
            _logged.Remove(key);
        if (instance != null && !switched) Log(LogLevel.Info, T("LogConnected"));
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
        string model = Safe(device.ModelFamily), id = Safe(device.VidPid);
        string version = Safe(device.DriverVersion), inf = Safe(device.DriverInf);
        LogChange("reader", $"{T("Unit")}: {model} ({id})", state: (model, id));
        LogChange("driver", $"{T("Driver")}: {version}" +
            (device.DriverDate is { } date ? $", {date:d}" : "") + (inf == "—" ? "" : $" ({inf})"),
            state: (version, device.DriverDate, inf));
    }

    private void LogSensor(BiometricDeviceInfo device)
    {
        LogChange("unit", F("LogUnit", UnitLabel, FirmwareLabel), state: (UnitLabel, FirmwareLabel));
        string maker = Journal.Field(SensorMaker, AccountName, device);
        string model = Journal.Field(SensorName, AccountName, device);
        LogChange("maker", $"{T("SensorMaker")}: {maker}", state: maker);
        LogChange("model", $"{T("Model")}: {model}", state: model);
        LogChange("kind", $"{T("SensorKind")}: {SensorKind}", state: _sensorType);
        LogChange("storage", $"{T("StorageBuiltIn")}: {BuiltInStorage}", LogLevel.Debug, state: _capabilities?.HasFlag(Capability.Database));
        LogChange("processing", $"{T("Processing")}: {Processing}", LogLevel.Debug, state: _capabilities?.HasFlag(Capability.Processing));
        LogChange("matching", $"{T("Matching")}: {Matching}", LogLevel.Debug, state: _capabilities?.HasFlag(Capability.Matching));
        LogChange("encryption", $"{T("LogEncryption")}: {Encryption}", LogLevel.Debug, state: _capabilities?.HasFlag(Capability.Encryption));
        LogChange("indicator", $"{T("Indicator")}: {Indicator}", LogLevel.Debug, state: _capabilities?.HasFlag(Capability.Indicator));
        LogChange("guide", $"{SampleLabel}: {Journal.Samples(_guide)}", LogLevel.Debug, state: _guide);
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

    internal const int MaxEntries = 10000;
    private bool _truncated;

    private void AppendLog(LogEntry entry)
    {
        if (Logs.Count >= MaxEntries)
        {
            if (!_truncated)
            {
                Logs[0] = new LogEntry { Level = LogLevel.Warning, Message = T("LogTruncated"),
                    Timestamp = Logs[0].Timestamp };
                _truncated = true;
            }
            Logs.RemoveAt(1);
        }
        Logs.Add(entry);
    }

    private void Log(LogLevel level, string message)
    {
        var entry = new LogEntry { Level = level, Message = message.ReplaceLineEndings(Environment.NewLine) };
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) AppendLog(entry);
        else dispatcher.BeginInvoke(() => AppendLog(entry));
    }
}
