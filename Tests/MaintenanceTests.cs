using System.IO;
using Dactyl.Models;
using Dactyl.Services;

namespace Dactyl.Diagnostics;

internal static class MaintenanceTests
{
    internal static void Run(Action<string, bool> test)
    {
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
