using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.Diagnostics;

internal static class MaintenanceTests
{
    private static async Task<bool> RestrictedClientAsync()
    {
        // Simulate the worker's non-owner access without a second account or a UAC prompt.
        var security = new PipeSecurity();
        using var user = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new(user.User!, MaintenanceSession.ClientRights,
            AccessControlType.Allow));
        string name = $"Dactyl.Test.{Guid.NewGuid():N}";
        using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
        using var client = MaintenanceSession.OpenClient(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await client.ConnectAsync(2000, deadline.Token);
            await server.WaitForConnectionAsync(deadline.Token);
            var request = MaintenanceSession.ReceiveAsync<bool>(server, deadline.Token);
            await MaintenanceSession.SendAsync(client, true).WaitAsync(deadline.Token);
            if (!await request) return false;
            var reply = MaintenanceSession.ReceiveAsync<int>(client, deadline.Token);
            await MaintenanceSession.SendAsync(server, 42).WaitAsync(deadline.Token);
            return await reply == 42;
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static async Task<bool> InterruptedExchangeAsync(bool disconnect, MaintenanceAction action = MaintenanceAction.ResetOwner)
    {
        string name = $"Dactyl.Test.{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = MaintenanceSession.OpenClient(name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(2000, deadline.Token);
        await server.WaitForConnectionAsync(deadline.Token);
        // No maintenance worker is involved. Read a single test frame, then withhold its reply.
        var reader = MaintenanceSession.ReceiveAsync<MaintenanceRequest>(client, deadline.Token);
        var response = MaintenanceSession.ExchangeAsync(server, new(action),
            _ => { }, TimeSpan.FromMilliseconds(700));
        if ((await reader).Action != action) return false;
        if (disconnect) client.Dispose();
        try { await response.WaitAsync(deadline.Token); return false; }
        catch (MaintenanceFailure ex) when (action != MaintenanceAction.RestartSensor)
        {
            return disconnect ? ex.InnerException is IOException : ex.InnerException is TimeoutException;
        }
        catch (TimeoutException ex) when (action == MaintenanceAction.RestartSensor)
        {
            return ex.Message == T("SensorTimeout");
        }
        catch (IOException) { return false; }
    }

    internal static void Run(Action<string, bool> test)
    {
        test("Maintenance client exchanges data without permission to create pipe instances",
            Task.Run(RestrictedClientAsync).GetAwaiter().GetResult());
        test("A lost maintenance reply leaves the result unconfirmed",
            Task.Run(() => InterruptedExchangeAsync(true)).GetAwaiter().GetResult());
        test("A stalled maintenance reply expires without retrying the request",
            Task.Run(() => InterruptedExchangeAsync(false)).GetAwaiter().GetResult());
        test("Driver installation without a reply is unconfirmed",
            Task.Run(() => InterruptedExchangeAsync(true, MaintenanceAction.InstallDriver)).GetAwaiter().GetResult());
        test("Restart without a reply does not claim a sensor fault",
            Task.Run(() => InterruptedExchangeAsync(true, MaintenanceAction.RestartSensor)).GetAwaiter().GetResult());
        var reader = new BiometricDeviceInfo { InstanceId = "reader", DevicePath = "path",
            HardwareIds = ["hardware"], DriverInf = "driver.inf", DriverVersion = "1.0" };
        var offer = new DriverOffer("id", 3, "hardware", "update", null, "terms", false)
            { TargetIdsKey = "hardware\0other" };
        var request = new MaintenanceRequest(MaintenanceAction.InstallDriver, reader, offer, "ru");
        using var stream = new MemoryStream();
        MaintenanceSession.SendAsync(stream, request).GetAwaiter().GetResult();
        stream.Position = 0;
        var received = MaintenanceSession.ReceiveAsync<MaintenanceRequest>(stream).GetAwaiter().GetResult();
        test("Maintenance preserves exact offer and chooses the freshly enumerated reader",
            received.Offer == offer && received.Language == "ru" &&
            ReferenceEquals(MaintenanceWorker.ResolveReader(received, [reader]), reader));
        bool Rejected(params BiometricDeviceInfo[] candidates)
        {
            try { MaintenanceWorker.ResolveReader(received, [.. candidates]); return false; }
            catch (ReaderChangedFailure) { return true; }
        }
        test("Maintenance rejects absent or duplicate readers", Rejected() && Rejected(reader, reader));
        test("Maintenance rejects changed driver IDs", Rejected(new BiometricDeviceInfo
            { InstanceId = "reader", DevicePath = "path", DriverInf = "driver.inf", DriverVersion = "1.0" }));
        test("Maintenance rejects a different reader", Rejected(new BiometricDeviceInfo
            { InstanceId = "other", DevicePath = "path", HardwareIds = ["hardware"], DriverInf = "driver.inf", DriverVersion = "1.0" }));
        var result = new MaintenanceReply(new("1.2", true, false), new ChipCountResult
            { Success = true, Response = new() { Success = true, OutputBytes = [4, 0], BytesReturned = 2 } });
        stream.SetLength(0);
        MaintenanceSession.SendAsync(stream, result).GetAwaiter().GetResult();
        stream.Position = 0;
        var reply = MaintenanceSession.ReceiveAsync<MaintenanceReply>(stream).GetAwaiter().GetResult();
        test("Maintenance preserves indicator and raw counter result",
            reply.Reading == result.Reading && reply.Count?.Response?.OutputBytes is [4, 0]);
        foreach (int length in new[] { -1, 0, int.MaxValue })
        {
            using var invalid = new MemoryStream(BitConverter.GetBytes(length));
            bool rejected = false;
            try { MaintenanceSession.ReceiveAsync<MaintenanceRequest>(invalid).GetAwaiter().GetResult(); }
            catch (InvalidDataException) { rejected = true; }
            test($"Reject invalid maintenance frame {length}", rejected);
        }
    }
}
