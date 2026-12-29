using System.Windows.Threading;
using BioKeyReset.Models;
using BioKeyReset.Native;
using BioKeyReset.Services;

namespace BioKeyReset.ViewModels;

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
        if (!focused) _touchTest?.Cancel();
        SyncRecognition();
    }

    internal bool HasEmptyEnrollmentList => CanEnroll && EnrolledFingers.Count == 0;
    private bool ShouldListen => IsFingersPage && IsIdle && _focused && CanEnroll && Features.CanRecognize && EnrolledFingers.Count > 0;

    private string RecognitionHint => HasEmptyEnrollmentList ? T("NoneEnrolled") :
        IsBusy || !_focused ? T("Paused") :
        !HasDevice ? T("NoReader") :
        !CanEnroll ? T("ListUnavailable") : !Features.CanRecognize ? T("UnknownSlot") : T("Touch");

    private void ClearMatch(string status)
    {
        _expiry.Stop();
        _lastScan = null;
        OnPropertyChanged(nameof(Highlight));
        IdentifyStatusText = status;
    }

    private void SyncRecognition()
    {
        if (!ShouldListen)
        {
            _identifyCts?.Cancel();
            ClearMatch(RecognitionHint);
            return;
        }
        if (IsIdentifying || SelectedDevice is not { } device) return;
        var items = EnrolledFingers.ToArray();
        _watch = RunIdentificationAsync(ct => Task.Run(() => _winBio.IdentifyFinger(device, items, ct), ct));
    }

    internal async Task RunIdentificationAsync(Func<CancellationToken, Task<IdentificationResult>> identify)
    {
        if (!IsIdle || IsIdentifying) return;
        if (EnrolledFingers.Count == 0)
        {
            ClearMatch(RecognitionHint);
            return;
        }
        using var cts = new CancellationTokenSource();
        _identifyCts = cts;
        IsIdentifying = true;
        ClearMatch(T("Touch"));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int matches = 0, misses = 0, rejected = 0;
        Log(LogLevel.Info, T("LogRecognition"));
        string? failure = null;
        try
        {
            do
            {
                var result = await identify(cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (result.Status is not (0 or WinBioNative.WINBIO_E_NO_MATCH or WinBioNative.WINBIO_E_BAD_CAPTURE))
                    throw new WinBioFailure(nameof(WinBioNative.WinBioIdentifyWithCallback), result.Status);

                if (result.Matched) matches++;
                else if (result.Status == WinBioNative.WINBIO_E_BAD_CAPTURE) rejected++;
                else misses++;

                _lastScan = result;
                IdentifyStatusText = result.Message;
                OnPropertyChanged(nameof(Highlight));
                _expiry.Stop();
                _expiry.Start();
                if (!ShouldListen) break;
                await Task.Delay(160, cts.Token);
            } while (ShouldListen);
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
