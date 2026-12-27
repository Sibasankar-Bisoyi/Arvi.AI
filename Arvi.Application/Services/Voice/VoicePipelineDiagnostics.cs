using Arvi.Application.Models.Settings;

namespace Arvi.Application.Services.Voice;

public sealed record VoicePipelineSnapshot(bool WakeReady, WakeSensitivity? Sensitivity, long ProcessedFrames,
    long WakeFrames, long WakeInferences, long WakeDetections, long SpeechStarts, long SpeechEnds,
    long SttRequests, long ChatSubmissions, string? LastError);

// One set of counters and sanitized error status per explicit voice run.
public sealed class VoicePipelineDiagnostics
{
    private int _wakeReady, _sensitivity = -1;
    private long _processed, _wakeFrames, _inferences, _detections, _starts, _ends, _stt, _chat;
    private string? _lastError;

    public VoicePipelineSnapshot Snapshot
    {
        get
        {
            var ready = Volatile.Read(ref _wakeReady) != 0;
            var sensitivity = Volatile.Read(ref _sensitivity);
            return new(ready, sensitivity < 0 ? null : (WakeSensitivity)sensitivity,
                Interlocked.Read(ref _processed), Interlocked.Read(ref _wakeFrames), Interlocked.Read(ref _inferences),
                Interlocked.Read(ref _detections), Interlocked.Read(ref _starts), Interlocked.Read(ref _ends),
                Interlocked.Read(ref _stt), Interlocked.Read(ref _chat), Volatile.Read(ref _lastError));
        }
    }

    internal void OpenWake(WakeSensitivity sensitivity)
    {
        Volatile.Write(ref _sensitivity, (int)sensitivity);
        Volatile.Write(ref _wakeReady, 1);
    }

    internal void CloseWake() => Volatile.Write(ref _wakeReady, 0);
    internal void ProcessFrame() => Interlocked.Increment(ref _processed);
    internal void ProcessWakeFrame(long inferences, bool detected)
    {
        Interlocked.Increment(ref _wakeFrames);
        Interlocked.Add(ref _inferences, inferences);
        if (detected) Interlocked.Increment(ref _detections);
    }

    internal void StartSpeech() => Interlocked.Increment(ref _starts);
    internal void EndSpeech() => Interlocked.Increment(ref _ends);
    public void RequestStt() => Interlocked.Increment(ref _stt);
    internal void SubmitChat() => Interlocked.Increment(ref _chat);
    public void SetError(string message) => Volatile.Write(ref _lastError, message);
}
