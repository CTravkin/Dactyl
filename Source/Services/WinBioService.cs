using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Dactyl.Models;
using Dactyl.Native;

namespace Dactyl.Services;

public sealed partial class WinBioService
{
    private readonly Action<LogLevel, string> _log;
    private readonly string _captureGate;

    public WinBioService(Action<LogLevel, string> log) : this(log, WbioServiceController.MaintenanceGate) { }

    internal WinBioService(Action<LogLevel, string> log, string captureGate)
    {
        _log = log;
        _captureGate = captureGate;
    }

    // Keep other Dactyl processes out until cancellation, WinBioWait and
    // WinBioCloseSession have all completed on this worker thread.
    internal T Capture<T>(CancellationToken token, Func<T> capture)
    {
        token.ThrowIfCancellationRequested();
        return WbioServiceController.Exclusive(capture, _captureGate);
    }

    private void CloseCapture(uint session, Delegate callback)
    {
        int hr = WinBioNative.WinBioCloseSession(session);
        GC.KeepAlive(callback);
        if (hr != WinBioNative.S_OK)
            _log(LogLevel.Warning, $"WinBioCloseSession: {WinBioNative.FormatHResult(hr)}");
    }

    // CancelAsync marks the token immediately and runs native callbacks off
    // the dispatcher. Workers still drain WinBioWait and dispose registrations
    // before closing the corresponding session.
    internal static async Task CancelScanAsync(CancellationTokenSource scan, Action<Exception> report)
    {
        try { await scan.CancelAsync(); }
        catch (Exception error) { report(error); }
    }

    private void CancelSession(uint session)
    {
        int hr = WinBioNative.WinBioCancel(session);
        if (hr != WinBioNative.S_OK)
            _log(LogLevel.Warning, $"WinBioCancel: {WinBioNative.FormatHResult(hr)}");
    }

    public List<WinBioNative.WINBIO_UNIT_SCHEMA> EnumUnits()
    {
        var list = new List<WinBioNative.WINBIO_UNIT_SCHEMA>();
        int hr = WinBioNative.WinBioEnumBiometricUnits(
            WinBioNative.WINBIO_TYPE_FINGERPRINT,
            out IntPtr arrayPtr,
            out IntPtr countPtr);

        if (hr != WinBioNative.S_OK)
            throw new WinBioFailure("WinBioEnumBiometricUnits", hr);

        try
        {
            int size = Marshal.SizeOf<WinBioNative.WINBIO_UNIT_SCHEMA>();
            int count = ArrayCount(arrayPtr, countPtr, int.MaxValue / size);
            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = IntPtr.Add(arrayPtr, i * size);
                list.Add(Marshal.PtrToStructure<WinBioNative.WINBIO_UNIT_SCHEMA>(itemPtr));
            }
        }
        finally
        {
            if (arrayPtr != IntPtr.Zero)
                WinBioNative.WinBioFree(arrayPtr);
        }

        return list;
    }

    public List<DatabaseRecordInfo> EnumDatabases()
    {
        var list = new List<DatabaseRecordInfo>();
        int hr = WinBioNative.WinBioEnumDatabases(
            WinBioNative.WINBIO_TYPE_FINGERPRINT,
            out IntPtr arrayPtr,
            out IntPtr countPtr);

        if (hr != WinBioNative.S_OK)
        {
            _log(LogLevel.Debug, $"WinBioEnumDatabases: {WinBioNative.FormatHResult(hr)}");
            return list;
        }

        try
        {
            int size = Marshal.SizeOf<WinBioNative.WINBIO_STORAGE_SCHEMA>();
            int count = ArrayCount(arrayPtr, countPtr, int.MaxValue / size);
            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = IntPtr.Add(arrayPtr, i * size);
                var schema = Marshal.PtrToStructure<WinBioNative.WINBIO_STORAGE_SCHEMA>(itemPtr);
                list.Add(new DatabaseRecordInfo
                {
                    DatabaseId = schema.DatabaseId,
                    Attributes = schema.Attributes,
                    FilePath = schema.FilePath ?? string.Empty,
                    FileExists = !string.IsNullOrEmpty(schema.FilePath) && File.Exists(schema.FilePath)
                });
            }
        }
        finally
        {
            if (arrayPtr != IntPtr.Zero)
                WinBioNative.WinBioFree(arrayPtr);
        }

        return list;
    }

    internal static int ArrayCount(IntPtr ptr, IntPtr count, int max)
    {
        long length = count.ToInt64();
        if (length < 0 || length > max || (length != 0 && ptr == IntPtr.Zero))
            throw new InvalidDataException(T("BadLength"));
        return (int)length;
    }

    internal static WinBioNative.WINBIO_UNIT_SCHEMA? MatchUnit(
        string instanceId, IReadOnlyList<WinBioNative.WINBIO_UNIT_SCHEMA> units)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return null;
        var matches = units.Where(u => instanceId.Equals(u.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].UnitId == 0 ||
            matches[0].BiometricFactor != WinBioNative.WINBIO_TYPE_FINGERPRINT ||
            matches[0].PoolType != WinBioNative.WINBIO_POOL_SYSTEM ||
            units.Count(u => u.UnitId == matches[0].UnitId) != 1)
            return null;
        return matches[0];
    }

    private void RequireUnit(BiometricDeviceInfo device)
    {
        if (device.WinBioUnitId is not > 0 || MatchUnit(device.InstanceId, EnumUnits())?.UnitId != device.WinBioUnitId)
            throw new EnrollmentFailure("ReaderChanged");
    }

    private void RequireMutationTarget(BiometricDeviceInfo device, string sid)
    {
        DeviceDiscoveryService.RequirePresent(device);
        RequireUnit(device);
        if (sid != CurrentSid) throw new EnrollmentFailure("SlotChanged");
    }

    internal static string CurrentSid
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return user.User?.Value ?? throw new EnrollmentFailure("SidMissing");
        }
    }

    private static WinBioNative.WINBIO_IDENTITY IdentityFor(string accountSid)
    {
        var sid = new SecurityIdentifier(accountSid);
        byte[] bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        return WinBioNative.WINBIO_IDENTITY.FromSidBytes(bytes);
    }

    private static uint OpenSession()
    {
        int hr = WinBioNative.WinBioOpenSession(WinBioNative.WINBIO_TYPE_FINGERPRINT,
            WinBioNative.WINBIO_POOL_SYSTEM, WinBioNative.WINBIO_FLAG_DEFAULT,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out uint session);
        if (hr != WinBioNative.S_OK)
            throw new WinBioFailure("WinBioOpenSession", hr);
        return session;
    }

    public List<EnrolledFingerItem> EnumCurrentUserEnrollments(BiometricDeviceInfo device)
    {
        uint session = OpenSession();
        try
        {
            return ReadEnrollments(session, device, CurrentSid);
        }
        finally
        {
            WinBioNative.WinBioCloseSession(session);
        }
    }

    internal (List<EnrolledFingerItem> Items, EnrollmentGuide Guide) ReadAccountAndGuide(BiometricDeviceInfo device)
    {
        uint session = OpenSession();
        try
        {
            var items = ReadEnrollments(session, device, CurrentSid);
            return (items, ReadGuide(session, device.WinBioUnitId!.Value));
        }
        finally { WinBioNative.WinBioCloseSession(session); }
    }

    // Locate reports only the touched unit. Do not identify a user or capture a sample.
    internal bool DetectTouch(BiometricDeviceInfo device, CancellationToken token) =>
        Capture(token, () => DetectTouchCore(device, token));

    private bool DetectTouchCore(BiometricDeviceInfo device, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireUnit(device);
        int status = -1;
        uint unit = 0;
        WinBioNative.LocateCallback callback = (_, result, id) => (status, unit) = (result, id);
        uint session = OpenSession();
        try
        {
            token.ThrowIfCancellationRequested();
            int hr = WinBioNative.WinBioLocateSensorWithCallback(session, callback, IntPtr.Zero);
            if (hr != 0) throw new WinBioFailure(nameof(WinBioNative.WinBioLocateSensorWithCallback), hr);
            using var registration = token.Register(() => CancelSession(session));
            hr = WinBioNative.WinBioWait(session);
            token.ThrowIfCancellationRequested();
            if (hr != 0) throw new WinBioFailure(nameof(WinBioNative.WinBioWait), hr);
            if (status != 0) throw new WinBioFailure(nameof(WinBioNative.WinBioLocateSensorWithCallback), status);
            RequireUnit(device);
            return unit == device.WinBioUnitId;
        }
        finally { CloseCapture(session, callback); }
    }

    private List<EnrolledFingerItem> ReadEnrollments(uint session, BiometricDeviceInfo device, string sid)
    {
        RequireUnit(device);
        uint unitId = device.WinBioUnitId!.Value;
        var identity = IdentityFor(sid);
        int hr = WinBioNative.WinBioEnumEnrollments(session, unitId, ref identity, out var ptr, out var count);
        if (hr is WinBioNative.WINBIO_E_UNKNOWN_ID or WinBioNative.WINBIO_E_DATABASE_NO_RESULTS)
            return [];
        if (hr != WinBioNative.S_OK)
            throw new WinBioFailure("WinBioEnumEnrollments", hr);

        try
        {
            var slots = new byte[ArrayCount(ptr, count, byte.MaxValue + 1)];
            if (slots.Length > 0)
                Marshal.Copy(ptr, slots, 0, slots.Length);
            return slots.Select(slot => new EnrolledFingerItem
            {
                UnitId = unitId,
                SubFactor = slot,
                AccountSid = sid,
                IsCurrentUser = true
            }).ToList();
        }
        finally
        {
            if (ptr != IntPtr.Zero) WinBioNative.WinBioFree(ptr);
        }
    }

    internal static bool HasSlot(IEnumerable<EnrolledFingerItem> items, uint unit, byte slot, string sid) =>
        unit != 0 && WinBioNative.IsFingerSlot(slot) && !string.IsNullOrEmpty(sid) &&
        items.Count(i => i.UnitId == unit && i.SubFactor == slot && i.AccountSid == sid && i.IsCurrentUser) == 1;

    internal static bool RemovalVerified(IEnumerable<EnrolledFingerItem> before,
        IReadOnlyList<EnrolledFingerItem> after, EnrolledFingerItem target) =>
        HasSlot(before, target.UnitId, target.SubFactor, target.AccountSid) &&
        after.All(item => item.UnitId == target.UnitId && item.IsCurrentUser &&
            item.AccountSid == target.AccountSid && item.SubFactor != target.SubFactor) &&
        before.Where(item => item.SubFactor != target.SubFactor)
            .All(item => HasSlot(after, item.UnitId, item.SubFactor, item.AccountSid));

    // Validate the current slot again in the same session used for deletion.
    public void CheckFinger(BiometricDeviceInfo device, EnrolledFingerItem item, bool delete = false)
    {
        if (!delete) CheckFingerCore(device, item, false);
        else WbioServiceController.Exclusive(() =>
        {
            CheckFingerCore(device, item, true);
            return true;
        });
    }

    private void CheckFingerCore(BiometricDeviceInfo device, EnrolledFingerItem item, bool delete)
    {
        uint session = OpenSession();
        try
        {
            string sid = CurrentSid;
            if (device.WinBioUnitId != item.UnitId || item.AccountSid != sid || !item.IsCurrentUser ||
                !HasSlot(ReadEnrollments(session, device, sid), item.UnitId, item.SubFactor, sid))
                throw new EnrollmentFailure("SlotChanged");

            if (!delete) return;
            var identity = IdentityFor(sid);
            RequireMutationTarget(device, sid);
            int hr = WinBioNative.WinBioDeleteTemplate(session, item.UnitId, ref identity, item.SubFactor);
            if (hr != WinBioNative.S_OK)
                throw new WinBioFailure("WinBioDeleteTemplate", hr);
        }
        finally
        {
            WinBioNative.WinBioCloseSession(session);
        }
    }

    internal static bool SameSid(WinBioNative.WINBIO_IDENTITY actual, string sid)
    {
        if (actual.Type != WinBioNative.WINBIO_ID_TYPE_SID) return false;
        var expected = IdentityFor(sid);
        return actual.SidSize == expected.SidSize &&
            actual.ToBytes().AsSpan(8, (int)actual.SidSize).SequenceEqual(expected.ToBytes().AsSpan(8, (int)expected.SidSize));
    }

    internal IdentificationResult IdentifyFinger(BiometricDeviceInfo device,
        IReadOnlyList<EnrolledFingerItem> items, CancellationToken ct) =>
        Capture(ct, () => IdentifyFingerCore(device, items, ct));

    private IdentificationResult IdentifyFingerCore(BiometricDeviceInfo device,
        IReadOnlyList<EnrolledFingerItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string sid = CurrentSid;
        RequireUnit(device);
        int status = WinBioNative.WINBIO_E_CAPTURE_ABORTED;
        uint unit = 0, reject = 0;
        byte slot = 0;
        WinBioNative.WINBIO_IDENTITY identity = default;
        WinBioNative.IdentifyCallback callback = (_, hr, id, ptr, sf, detail) =>
        {
            status = hr;
            unit = id;
            reject = detail;
            slot = sf;
            if (hr == WinBioNative.S_OK && ptr != IntPtr.Zero)
                identity = Marshal.PtrToStructure<WinBioNative.WINBIO_IDENTITY>(ptr);
        };

        uint session = OpenSession();
        try
        {
            ct.ThrowIfCancellationRequested();
            int hr = WinBioNative.WinBioIdentifyWithCallback(session, callback, IntPtr.Zero);
            if (hr != WinBioNative.S_OK)
                throw new WinBioFailure(nameof(WinBioNative.WinBioIdentifyWithCallback), hr);

            // Erst nach Auftragserteilung registrieren. Bei früherem Abbruch läuft der Handler sofort.
            using var registration = ct.Register(() => CancelSession(session));
            hr = WinBioNative.WinBioWait(session);
            ct.ThrowIfCancellationRequested();
            if (hr != WinBioNative.S_OK)
                throw new WinBioFailure(nameof(WinBioNative.WinBioWait), hr);
            if (status != WinBioNative.S_OK)
                return new(Status: status, RejectDetail: reject);

            RequireUnit(device);
            if (unit != device.WinBioUnitId || !SameSid(identity, sid) || !HasSlot(items, unit, slot, sid))
                return new();
            return new(unit, slot);
        }
        finally { CloseCapture(session, callback); }
    }
}
