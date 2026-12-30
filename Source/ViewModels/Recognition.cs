using System.Windows.Threading;
using Dactyl.Models;
using Dactyl.Native;
using Dactyl.Services;

namespace Dactyl.ViewModels;

public sealed partial class MainViewModel
{
    private bool _focused;
    private Task _watch = Task.CompletedTask;
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(2) };

    public bool ShowHands
    {
        get => _settings.ShowHands;
        set
        {
            if (_settings.ShowHands == value) return;
            _settings.ShowHands = value;
            SaveSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowList));
        }
    }

    public bool ShowList { get => !ShowHands; set { if (value) ShowHands = false; } }
    public byte Highlight => _lastScan?.Matched == true ? _lastScan.Slot : (byte)0;

    internal void SetFocused(bool focused)
    {
        _focused = focused;
        if (!focused) CancelScan(_touchTest);
        SyncRecognition();
    }

    private void CancelScan(CancellationTokenSource? scan)
    {
        if (scan != null) _ = WinBioService.CancelScanAsync(scan, error => Log(LogLevel.Error, Journal.Error(error)));
    }

    internal bool HasEmptyEnrollmentList => HasEnrollmentList && EnrolledFingers.Count == 0;
    private bool _waitingForService;
    private bool ShouldListen => IsFingersPage && IsIdle && _focused && !_waitingForService && CanEnroll &&
        Features.CanRecognize && EnrolledFingers.Count > 0;

    private string RecognitionHint => HasEmptyEnrollmentList ? T("NoneEnrolled") :
        IsBusy || !_focused || _waitingForService ? T("Paused") :
        !HasDevice ? T("NoReader") :
        !CanEnroll ? T("ListUnavailable") : !Features.CanRecognize ? T("UnknownSlot") : SensorHint("Touch");

    private string ScanMessage(IdentificationResult scan) => scan.Status == WinBioNative.WINBIO_E_BAD_CAPTURE
        ? SensorHint("BadCapture") : scan.Message;

    private void ClearMatch(string status)
    {
        _expiry.Stop();
        _lastScan = null;
        OnPropertyChanged(nameof(Highlight));
        IdentifyStatusText = status;
    }

    private void SyncRecognition()
    {
        if (_waitingForService && IsIdle && IsFingersPage && _focused && !IsIdentifying &&
            _serviceState == AdvApi32Native.SERVICE_STOPPED && HasDevice && !ServiceDisabled)
        {
            // A new foreground request may start an idle service on demand.
            // Periodic status polling alone must not start it.
            _ = RefreshAllAsync();
            return;
        }
        if (!ShouldListen)
        {
            CancelScan(_identifyCts);
            ClearMatch(RecognitionHint);
            return;
        }
        if (IsIdentifying || SelectedDevice is not { } device) return;
        var items = EnrolledFingers.ToArray();
        _watch = RunIdentificationAsync(ct => Task.Run(() => _winBio.IdentifyFinger(device, items, ct), ct));
    }

    private async Task<bool> WaitForNextScanAsync(CancellationToken token, int retry)
    {
        if (!ShouldListen) return false;
        await Task.Delay(retry == 0 ? 160 : 250 << (retry - 1), token);
        return ShouldListen;
    }

    // Retry only interrupted or contended read-only scans. A fresh capture opens
    // a new session and revalidates the unit. Never retry a locally canceled scan.
    private static bool IsTransient(int status) => status is WinBioNative.WINBIO_E_DEVICE_BUSY
        or WinBioNative.WINBIO_E_SESSION_BUSY or WinBioNative.WINBIO_E_CAPTURE_ABORTED
        or WinBioNative.WINBIO_E_CANCELED;

    internal async Task RunIdentificationAsync(Func<CancellationToken, Task<IdentificationResult>> identify,
        Func<CancellationToken, Task<bool>>? waitForNext = null)
    {
        if (!IsIdle || IsIdentifying) return;
        if (EnrolledFingers.Count == 0)
        {
            ClearMatch(RecognitionHint);
            return;
        }
        int retries = 0;
        bool busy = false;
        waitForNext ??= token => WaitForNextScanAsync(token, busy ? 3 : retries);
        using var cts = new CancellationTokenSource();
        _identifyCts = cts;
        IsIdentifying = true;
        ClearMatch(SensorHint("Touch"));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int matches = 0, misses = 0, rejected = 0;
        Log(LogLevel.Info, T("LogRecognition"));
        string? failure = null;
        try
        {
            do
            {
                cts.Token.ThrowIfCancellationRequested();
                IdentificationResult result;
                try
                {
                    if (busy) ClearMatch(SensorHint("Touch"));
                    busy = false;
                    result = await identify(cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    if (!result.Matched && !result.IsNoMatch && result.Status != WinBioNative.WINBIO_E_BAD_CAPTURE)
                        throw new WinBioFailure(nameof(WinBioNative.WinBioIdentifyWithCallback), result.Status);
                }
                catch (MaintenanceBusyFailure) when (!cts.IsCancellationRequested)
                {
                    // No capture started. Keep listening only while the page remains active.
                    ClearMatch(T("MaintenanceBusy"));
                    busy = true;
                    continue;
                }
                catch (WinBioFailure ex) when (!cts.IsCancellationRequested && retries < 3 && IsTransient(ex.Status))
                {
                    retries++;
                    ClearMatch(T("RetryScan"));
                    Log(LogLevel.Warning, $"{T("RetryScan")} ({retries}/3) · {Journal.Error(ex)}");
                    continue;
                }

                retries = 0;
                if (result.Matched) matches++;
                else if (result.IsNoMatch) misses++;
                else rejected++;

                _lastScan = result;
                IdentifyStatusText = ScanMessage(result);
                OnPropertyChanged(nameof(Highlight));
                _expiry.Stop();
                _expiry.Start();
            } while (await waitForNext(cts.Token));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                ClearMatch(T("ScanError"));
                failure = Journal.Error(ex);
            }
        }
        finally
        {
            var summary = $"{T("LogRecognition")}: {F("LogMatches", matches, misses, rejected)}";
            if (failure != null) summary += Environment.NewLine + failure;
            Log(failure == null ? LogLevel.Info : LogLevel.Error, Journal.Timed(summary, started));
            _identifyCts = null;
            IsIdentifying = false;
            // Tab or focus may have returned while WinBioWait was draining the callback.
            if (cts.IsCancellationRequested && ShouldListen) SyncRecognition();
        }
    }
}
