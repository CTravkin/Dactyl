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
    private const int Limit = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };
    private NamedPipeServerStream? _pipe;
    private Process? _worker;
    internal bool Active => _pipe?.IsConnected == true;
    internal event Action? Changed;

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static async Task SendAsync<T>(Stream stream, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (bytes.Length > Limit) throw new InvalidDataException();
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length)).ConfigureAwait(false);
        await stream.WriteAsync(bytes).ConfigureAwait(false);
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
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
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
            await _pipe.WaitForConnectionAsync(timeout.Token);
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
            Changed?.Invoke();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { throw new TimeoutException(); }
    }

    internal async Task<MaintenanceReply> RunAsync(MaintenanceRequest request, Action<string> progress, Action<string> log)
    {
        MaintenanceReply reply;
        bool sent = false;
        try
        {
            if (!Active) await ConnectAsync();
            var pipe = _pipe ?? throw new IOException();
            await SendAsync(pipe, request);
            sent = true;
            do
            {
                reply = await ReceiveAsync<MaintenanceReply>(pipe);
                if (reply.Progress != null) progress(reply.Progress);
            } while (reply.Progress != null);
        }
        catch (Exception e)
        {
            Dispose();
            // Never retry a command automatically if its reply was lost.
            if (sent && request.Action is MaintenanceAction.Erase or MaintenanceAction.ResetOwner)
                throw new MaintenanceFailure(e);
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
        using var pipe = new NamedPipeClientStream(".", "Dactyl-" + args[2], PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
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
