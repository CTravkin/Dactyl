using System.Windows.Threading;
using BioKeyReset.Models;
using BioKeyReset.Native;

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
    private bool ShouldListen => IsFingersPage && IsIdle && _focused && CanEnroll && EnrolledFingers.Count > 0;

    private string RecognitionHint => HasEmptyEnrollmentList ? T("NoneEnrolled") :
        IsBusy || !_focused ? T("Paused") :
        !HasDevice ? T("NoReader") :
        !CanEnroll ? T("ListUnavailable") : T("Touch");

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
        try
        {
            do
            {
                var result = await identify(cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if (result.Status is not (0 or WinBioNative.WINBIO_E_NO_MATCH or WinBioNative.WINBIO_E_BAD_CAPTURE))
                    throw new InvalidOperationException(WinBioNative.FormatHResult(result.Status));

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
                Log(LogLevel.Error, ex.Message);
            }
        }
        finally
        {
            _identifyCts = null;
            IsIdentifying = false;
            // Tab or focus may have returned while WinBioWait was draining the callback.
            if (cts.IsCancellationRequested && ShouldListen) SyncRecognition();
        }
    }
}
