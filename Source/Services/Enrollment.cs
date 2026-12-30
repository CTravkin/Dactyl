using System.Runtime.InteropServices;
using Dactyl.Models;
using static Dactyl.Native.WinBioNative;

namespace Dactyl.Services;

internal readonly record struct EnrollmentProgress(int Accepted, string Hint, bool Ready = false,
    int? Percent = null, int? Expected = null);

internal interface IEnrollmentService
{
    void CheckFinger(BiometricDeviceInfo device, EnrolledFingerItem item, bool delete);
    List<EnrolledFingerItem> EnumCurrentUserEnrollments(BiometricDeviceInfo device);
    List<EnrolledFingerItem> Enroll(BiometricDeviceInfo device, byte slot, string sid,
        IProgress<EnrollmentProgress> progress, Task approval, CancellationToken token);
    void LogFailure(Exception error);
    void LogEvent(LogLevel level, string message);
}

internal sealed class WinBioFailure(string operation, int hr)
    : InvalidOperationException($"{operation}: {FormatHResult(hr)}")
{
    internal int Status => hr;
}

internal sealed class EnrollmentFailure(string key) : InvalidOperationException(T(key))
{
    internal string Key => key;
}

public sealed partial class WinBioService : IEnrollmentService
{
    internal static byte ChooseSlot(IEnumerable<EnrolledFingerItem> items, byte choice)
    {
        var occupied = items.Select(i => i.SubFactor).ToHashSet();
        if (choice != 0)
            return choice <= 10 && !occupied.Contains(choice) ? choice : (byte)0;
        for (byte slot = 0xF5; slot <= 0xFE; slot++)
            if (!occupied.Contains(slot)) return slot;
        return 0;
    }

    void IEnrollmentService.LogFailure(Exception error) => _log(LogLevel.Error, Journal.Error(error));
    void IEnrollmentService.LogEvent(LogLevel level, string message) => _log(level, message);

    private static void CheckEnrollment(int hr, string operation)
    {
        if (hr == S_OK) return;
        throw new WinBioFailure(operation, hr);
    }

    private int Capture(uint session, CancellationToken token)
    {
        int status = WINBIO_E_CAPTURE_ABORTED;
        EnrollCallback callback = (_, hr, _) => status = hr;
        token.ThrowIfCancellationRequested();
        CheckEnrollment(WinBioEnrollCaptureWithCallback(session, callback, IntPtr.Zero), nameof(WinBioEnrollCaptureWithCallback));
        try
        {
            using var cancel = token.Register(() => CancelSession(session));
            int hr = WinBioWait(session);
            token.ThrowIfCancellationRequested();
            CheckEnrollment(hr, nameof(WinBioWait));
            return status;
        }
        finally { GC.KeepAlive(callback); }
    }

    internal static EnrollmentGuide ReadGuide(uint session, uint unit)
    {
        const uint unitProperty = 2, sampleHint = 1, extendedEngineInfo = 3;
        if (WinBioGetProperty(session, unitProperty, extendedEngineInfo, unit, IntPtr.Zero, 0,
            out var data, out var size) == S_OK && data != IntPtr.Zero)
        {
            try
            {
                // WINBIO_EXTENDED_ENGINE_INFO up to and including Fingerprint.EnrollmentRequirements.
                if (size >= 36 && Marshal.ReadInt32(data, 4) == WINBIO_TYPE_FINGERPRINT)
                {
                    var guide = EnrollmentGuide.Create(Marshal.ReadInt32(data, 12), Marshal.ReadInt32(data, 16),
                        Marshal.ReadInt32(data, 20), Marshal.ReadInt32(data, 24), Marshal.ReadInt32(data, 28),
                        Marshal.ReadInt32(data, 32));
                    if (guide.Total > 0) return guide;
                }
            }
            finally { WinBioFree(data); }
        }
        if (WinBioGetProperty(session, unitProperty, sampleHint, unit, IntPtr.Zero, 0,
            out data, out size) != S_OK || data == IntPtr.Zero) return default;
        try { return size == sizeof(int) ? EnrollmentGuide.Create(Marshal.ReadInt32(data)) : default; }
        finally { WinBioFree(data); }
    }

    // Read only the fixed header of WINBIO_EXTENDED_ENROLLMENT_STATUS.
    private static int? ProgressPercent(uint session, uint unit, byte slot)
    {
        const uint unitProperty = 2, extendedEnrollmentStatus = 5;
        if (WinBioGetProperty(session, unitProperty, extendedEnrollmentStatus, unit, IntPtr.Zero, 0,
            out var data, out var size) != S_OK || data == IntPtr.Zero) return null;
        try { return ReadProgress(data, size, slot); }
        finally { WinBioFree(data); }
    }

    internal static int? ReadProgress(IntPtr data, nuint size, byte slot)
    {
        if (data == IntPtr.Zero || size < 17 || Marshal.ReadInt32(data) != WINBIO_I_MORE_DATA ||
            Marshal.ReadInt32(data, 12) != WINBIO_TYPE_FINGERPRINT || Marshal.ReadByte(data, 16) != slot)
            return null;
        int percent = Marshal.ReadInt32(data, 8);
        return percent is > 0 and < 100 ? percent : null;
    }

    internal static void Collect(Func<int> capture, Func<int?> percent, IProgress<EnrollmentProgress> progress,
        Task approval, CancellationToken token, EnrollmentGuide guide = default)
    {
        int accepted = 0;
        int? lastPercent = null;
        if (guide.Total > 0)
        {
            lastPercent = 0;
            progress.Report(new(0, guide.Hint(0), Percent: 0, Expected: guide.Total));
        }
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int status = capture();
            if (status == S_OK) break;
            if (status == WINBIO_I_MORE_DATA)
            {
                accepted++;
                // An estimate can never finish enrollment. Only a successful capture can.
                int? reported = percent();
                if (reported.HasValue) lastPercent = Math.Max(lastPercent ?? 0, reported.Value);
                else if (accepted < guide.Total)
                    lastPercent = Math.Max(lastPercent ?? 0, 100 * accepted / guide.Total);
                else lastPercent = null;
                progress.Report(new(accepted, guide.Hint(accepted), Percent: lastPercent,
                    Expected: guide.Expected(accepted)));
            }
            else if (status == WINBIO_E_BAD_CAPTURE)
                progress.Report(new(accepted, "BadCapture", Percent: lastPercent, Expected: guide.Expected(accepted)));
            else CheckEnrollment(status, nameof(WinBioEnrollCaptureWithCallback));
        }

        progress.Report(new(++accepted, "CaptureComplete", true, 100));
        approval.WaitAsync(token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
    }

    List<EnrolledFingerItem> IEnrollmentService.Enroll(BiometricDeviceInfo device, byte slot, string sid,
        IProgress<EnrollmentProgress> progress, Task approval, CancellationToken token) =>
        WbioServiceController.Exclusive(() => EnrollExclusive(device, slot, sid, progress, approval, token));

    // The synchronous worker keeps its mutex until Commit or Discard and session close.
    private List<EnrolledFingerItem> EnrollExclusive(BiometricDeviceInfo device, byte slot, string sid,
        IProgress<EnrollmentProgress> progress, Task approval, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsFingerSlot(slot) || sid != CurrentSid) throw new EnrollmentFailure("SlotChanged");
        uint session = OpenSession();
        bool pending = false;
        try
        {
            if (ReadEnrollments(session, device, sid).Any(i => i.SubFactor == slot))
                throw new EnrollmentFailure("SlotChanged");
            uint unit = device.WinBioUnitId!.Value;
            token.ThrowIfCancellationRequested();
            var guide = ReadGuide(session, unit);
            RequireMutationTarget(device, sid);
            token.ThrowIfCancellationRequested();
            using (token.Register(() => CancelSession(session)))
            {
                token.ThrowIfCancellationRequested();
                CheckEnrollment(WinBioEnrollBegin(session, slot, unit), nameof(WinBioEnrollBegin));
                pending = true;
            }
            Collect(() => Capture(session, token), () => ProgressPercent(session, unit, slot),
                progress, approval, token, guide);
            RequireMutationTarget(device, sid);
            token.ThrowIfCancellationRequested();
            CheckEnrollment(WinBioEnrollCommit(session, out var identity, out byte isNew), nameof(WinBioEnrollCommit));
            pending = false;
            if (isNew == 0) throw new EnrollmentFailure("DuplicatePrint");
            if (isNew == 1 && SameSid(identity, sid))
            {
                try
                {
                    var updated = ReadEnrollments(session, device, sid);
                    if (HasSlot(updated, unit, slot, sid)) return updated;
                }
                catch (Exception e) { ((IEnrollmentService)this).LogFailure(e); }
            }
            throw new EnrollmentFailure("EnrollmentUnconfirmed");
        }
        finally
        {
            try
            {
                if (pending && WinBioEnrollDiscard(session) != S_OK)
                    _log(LogLevel.Warning, T("DiscardError"));
            }
            finally { WinBioCloseSession(session); }
        }
    }
}
