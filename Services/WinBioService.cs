using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using BioKeyReset.Models;
using BioKeyReset.Native;

namespace BioKeyReset.Services;

public sealed class WinBioService
{
    private readonly Action<LogLevel, string> _log;

    public WinBioService(Action<LogLevel, string> log)
    {
        _log = log;
    }

    public List<WinBioNative.WINBIO_UNIT_SCHEMA> EnumUnits()
    {
        var list = new List<WinBioNative.WINBIO_UNIT_SCHEMA>();
        int hr = WinBioNative.WinBioEnumBiometricUnits(
            WinBioNative.WINBIO_TYPE_FINGERPRINT,
            out IntPtr arrayPtr,
            out IntPtr countPtr);

        if (hr != WinBioNative.S_OK)
        {
            _log(LogLevel.Warning, $"WinBioEnumBiometricUnits: {WinBioNative.FormatHResult(hr)}");
            return list;
        }

        try
        {
            int count = countPtr.ToInt32();
            int size = Marshal.SizeOf<WinBioNative.WINBIO_UNIT_SCHEMA>();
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
            int count = countPtr.ToInt32();
            int size = Marshal.SizeOf<WinBioNative.WINBIO_STORAGE_SCHEMA>();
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

    internal static WinBioNative.WINBIO_UNIT_SCHEMA? MatchUnit(
        string instanceId, IReadOnlyList<WinBioNative.WINBIO_UNIT_SCHEMA> units)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return null;
        var matches = units.Where(u => instanceId.Equals(u.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].UnitId == 0 ||
            matches[0].PoolType != WinBioNative.WINBIO_POOL_SYSTEM ||
            units.Count(u => u.UnitId == matches[0].UnitId) != 1)
            return null;
        return matches[0];
    }

    private void RequireUnit(BiometricDeviceInfo device)
    {
        if (device.WinBioUnitId is not > 0 || MatchUnit(device.InstanceId, EnumUnits())?.UnitId != device.WinBioUnitId)
            throw new InvalidOperationException("Gerätezuordnung geändert. Bitte den Status aktualisieren.");
    }

    internal static string CurrentSid
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return user.User?.Value ?? throw new InvalidOperationException("Benutzer-SID nicht verfügbar.");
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
            throw new InvalidOperationException($"WinBioOpenSession: {WinBioNative.FormatHResult(hr)}");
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

    private List<EnrolledFingerItem> ReadEnrollments(uint session, BiometricDeviceInfo device, string sid)
    {
        RequireUnit(device);
        uint unitId = device.WinBioUnitId!.Value;
        var identity = IdentityFor(sid);
        int hr = WinBioNative.WinBioEnumEnrollments(session, unitId, ref identity, out var ptr, out var count);
        if (hr is WinBioNative.WINBIO_E_UNKNOWN_ID or WinBioNative.WINBIO_E_DATABASE_NO_RESULTS)
            return [];
        if (hr != WinBioNative.S_OK)
            throw new InvalidOperationException($"WinBioEnumEnrollments: {WinBioNative.FormatHResult(hr)}");

        try
        {
            var slots = new byte[count.ToInt32()];
            if (slots.Length > 0)
                Marshal.Copy(ptr, slots, 0, slots.Length);
            return slots.Select(slot => new EnrolledFingerItem
            {
                UnitId = unitId,
                SubFactor = slot,
                FingerName = WinBioNative.GetSubFactorName(slot),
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

    // Vor dem Dialog prüfen und direkt vor dem Löschen in derselben Sitzung erneut prüfen.
    public void CheckFinger(BiometricDeviceInfo device, EnrolledFingerItem item, bool delete = false)
    {
        uint session = OpenSession();
        try
        {
            string sid = CurrentSid;
            if (device.WinBioUnitId != item.UnitId || item.AccountSid != sid || !item.IsCurrentUser ||
                !HasSlot(ReadEnrollments(session, device, sid), item.UnitId, item.SubFactor, sid))
                throw new InvalidOperationException("Konto, Gerät oder Finger-Slot geändert. Bitte den Status aktualisieren.");

            if (!delete) return;
            var identity = IdentityFor(sid);
            RequireUnit(device);
            int hr = WinBioNative.WinBioDeleteTemplate(session, item.UnitId, ref identity, item.SubFactor);
            if (hr != WinBioNative.S_OK)
                throw new InvalidOperationException($"WinBioDeleteTemplate: {WinBioNative.FormatHResult(hr)}");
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

    public (bool matched, string message) IdentifyFinger(BiometricDeviceInfo device,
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
                throw new InvalidOperationException($"WinBioIdentifyWithCallback: {WinBioNative.FormatHResult(hr)}");

            // Erst nach Auftragserteilung registrieren. Bei früherem Abbruch läuft der Handler sofort.
            using var registration = ct.Register(() => WinBioNative.WinBioCancel(session));
            hr = WinBioNative.WinBioWait(session);
            ct.ThrowIfCancellationRequested();
            if (hr != WinBioNative.S_OK)
                throw new InvalidOperationException($"WinBioWait: {WinBioNative.FormatHResult(hr)}");
            if (status != WinBioNative.S_OK)
                return (false, $"{WinBioNative.FormatHResult(status)} (RejectDetail={reject})");

            RequireUnit(device);
            if (unit != device.WinBioUnitId || !SameSid(identity, sid) || !HasSlot(items, unit, slot, sid))
                return (false, "Kein Treffer für dieses Gerät und Konto in der aktuellen Liste.");
            return (true, $"Erkannt: {WinBioNative.GetSubFactorName(slot)} (Unit #{unit}, Slot 0x{slot:X2})");
        }
        finally
        {
            WinBioNative.WinBioCloseSession(session);
            GC.KeepAlive(callback);
        }
    }
}
