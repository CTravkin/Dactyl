using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using Dactyl.Models;
using Microsoft.Win32.SafeHandles;

namespace Dactyl.Services;

internal enum MaintenanceAction
{
    StartService, RestartService, RestartSensor, Read, ReadCounter, IndicatorOn, IndicatorOff,
    Erase, ResetOwner, InstallDriver
}

internal sealed record MaintenanceRequest(MaintenanceAction Action, BiometricDeviceInfo? Reader = null,
    DriverOffer? Offer = null, string Language = "en");

internal sealed record MaintenanceReply(WbdiReading? Reading = null, ChipCountResult? Count = null,
    bool Reboot = false, string? Error = null, bool Uncertain = false,
    string? Progress = null, string[]? Messages = null);

// The unelevated window owns the only server instance. The elevated client never
// impersonates the caller or gives the server an impersonatable administrator token.
internal sealed class MaintenanceSession : IDisposable
{
    internal const string Switch = "--maintenance-session";
    internal static bool CanLaunch => string.Equals(Path.GetFileName(Environment.ProcessPath), "Dactyl.exe",
        StringComparison.OrdinalIgnoreCase);
    // An administrator supplying separate UAC credentials does not own the pipe.
    internal const PipeAccessRights ClientRights = PipeAccessRights.ReadData | PipeAccessRights.WriteData |
        PipeAccessRights.ReadAttributes | PipeAccessRights.Synchronize;
    private const int Limit = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    private NamedPipeServerStream? _pipe;
    private Process? _worker;
    internal bool Active => _pipe?.IsConnected == true;
    internal bool DriverPending => _pipe == null && _worker != null;
    internal event Action? Changed;

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static async Task SendAsync<T>(Stream stream, T value, CancellationToken token = default)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > Limit) throw new InvalidDataException();
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    internal static async Task<T> ReceiveAsync<T>(Stream stream, CancellationToken token = default)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int size = BitConverter.ToInt32(header);
        if (size is <= 0 or > Limit) throw new InvalidDataException();
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException();
    }

    private async Task ConnectAsync()
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException();
        if (!CanLaunch)
            throw new InvalidOperationException(T("NeedsAdmin"));
        var security = new PipeSecurity();
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            ClientRights, AccessControlType.Allow));
        using var owner = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new(owner.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        var id = Guid.NewGuid().ToString("N");
        _pipe = NamedPipeServerStreamAcl.Create("Dactyl-" + id, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
        try
        {
            var start = new ProcessStartInfo(path)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                ArgumentList = { Switch, Environment.ProcessId.ToString(), id }
            };
            _worker = Process.Start(start) ?? throw new InvalidOperationException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var connected = _pipe.WaitForConnectionAsync(timeout.Token);
            var exited = _worker.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(connected, exited) == exited && _worker.HasExited)
                throw new IOException();
            await connected;
            if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var pid) || pid != _worker.Id ||
                !(await ReceiveAsync<bool>(_pipe, timeout.Token)))
                throw new IOException();
            var worker = _worker;
            var dispatcher = Application.Current.Dispatcher;
            worker.Exited += (_, _) => dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(worker, _worker)) Dispose();
            });
            worker.EnableRaisingEvents = true;
            await timeout.CancelAsync();
            Changed?.Invoke();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { throw new TimeoutException(); }
    }

    internal static async Task<MaintenanceReply> ExchangeAsync(Stream pipe, MaintenanceRequest request,
        Action<string> progress, TimeSpan? timeout = null)
    {
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(20));
        try
        {
            // A stalled pipe must not hold the window open. Disconnecting the client does not
            // kill a running device operation or release the worker's maintenance mutex.
            await SendAsync(pipe, request, deadline.Token);
            while (true)
            {
                deadline.CancelAfter(timeout ?? (request.Action == MaintenanceAction.InstallDriver
                    ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(2)));
                var reply = await ReceiveAsync<MaintenanceReply>(pipe, deadline.Token);
                if (reply.Progress == null) return reply;
                if (reply.Progress.Length > 0) progress(reply.Progress);
            }
        }
        catch (Exception error)
        {
            Exception failure = error is OperationCanceledException ? new TimeoutException(null, error) : error;
            // A write failure can race delivery. Never repeat a request with an uncertain outcome.
            if (request.Action is MaintenanceAction.Erase or MaintenanceAction.ResetOwner or MaintenanceAction.InstallDriver)
                throw new MaintenanceFailure(failure);
            if (request.Action == MaintenanceAction.RestartSensor)
                throw new TimeoutException(T("SensorTimeout"), failure);
            if (failure != error) throw failure;
            throw;
        }
    }

    internal async Task<MaintenanceReply> RunAsync(MaintenanceRequest request, Action<string> progress, Action<string> log)
    {
        if (DriverPending) throw new MaintenanceBusyFailure();
        MaintenanceReply reply;
        try
        {
            if (!Active) await ConnectAsync();
            reply = await ExchangeAsync(_pipe ?? throw new IOException(), request, progress);
        }
        catch (MaintenanceFailure) when (request.Action == MaintenanceAction.InstallDriver && _worker != null)
        {
            // Disconnect now, retain the process exit notification. An interrupted
            // Windows Update request can keep running after the reply deadline.
            _pipe?.Dispose();
            _pipe = null;
            Changed?.Invoke();
            throw;
        }
        catch
        {
            Dispose();
            throw;
        }
        foreach (var message in reply.Messages ?? []) log(message);
        if (reply.Error is string error)
        {
            if (reply.Uncertain) throw new MaintenanceFailure(new InvalidOperationException(error));
            if (error == T("ReaderChanged")) throw new ReaderChangedFailure();
            if (error == T("MaintenanceBusy")) throw new MaintenanceBusyFailure();
            throw new InvalidOperationException(error);
        }
        return reply;
    }

    public void Dispose()
    {
        _pipe?.Dispose();
        _pipe = null;
        _worker?.Dispose();
        _worker = null;
        Changed?.Invoke();
    }

    internal static NamedPipeClientStream OpenClient(string name) =>
        new(".", name, ClientRights, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification,
            HandleInheritability.None);

    internal static async Task<int> ServeAsync(string[] args)
    {
        using var user = WindowsIdentity.GetCurrent();
        if (args.Length != 3 || !int.TryParse(args[1], out int pid) || !Guid.TryParseExact(args[2], "N", out _) ||
            !new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) return 1;
        using var parent = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        if (parent.SessionId != self.SessionId ||
            !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(Environment.ProcessPath), "Dactyl.exe", StringComparison.OrdinalIgnoreCase))
            return 1;
        using var pipe = OpenClient("Dactyl-" + args[2]);
        await pipe.ConnectAsync(10000);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int server) || server != pid || parent.HasExited)
            return 1;
        using var lifetime = new CancellationTokenSource();
        var app = Application.Current;
        parent.Exited += (_, _) => app.Dispatcher.BeginInvoke(() => lifetime.Cancel());
        parent.EnableRaisingEvents = true;
        await SendAsync(pipe, true);
        while (!parent.HasExited)
        {
            var request = await ReceiveAsync<MaintenanceRequest>(pipe, lifetime.Token);
            if (parent.HasExited) break;
            var result = await MaintenanceWorker.ExecuteAsync(request,
                key => SendAsync(pipe, new MaintenanceReply(Progress: key)).GetAwaiter().GetResult(), lifetime.Token);
            await SendAsync(pipe, result);
        }
        return 0;
    }
}
