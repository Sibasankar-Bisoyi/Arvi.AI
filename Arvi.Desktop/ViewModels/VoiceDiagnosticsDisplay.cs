using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;

namespace Arvi.Desktop.ViewModels;

internal static class VoiceDiagnosticsDisplay
{
    public static string Format(AudioCaptureStatus capture, VoicePipelineSnapshot? pipeline, string? selected, string? state = null)
    {
        var lines = new List<string>();
        if (state is not null) lines.Add($"Voice state: {state}");
        lines.Add($"Microphone: {selected ?? capture.Metrics?.EndpointName ?? "No selection"}   Capture: {capture.State}");
        if (capture.Metrics is { } audio)
        {
            if (audio.NativeFormat is { } format)
            {
                if (audio.EndpointName is { } endpoint && endpoint != selected && selected is not null)
                    lines.Add($"Measured endpoint: {endpoint}");
                lines.Add($"Input: {format.SampleRate} Hz, {format.Channels} ch, {format.BitsPerSample}-bit {format.Encoding}   Output: 16,000 Hz mono PCM16");
            }
            lines.Add($"WASAPI callbacks: {audio.DataCallbacks:N0}   Input bytes: {audio.InputBytes:N0}");
            lines.Add($"PCM frames produced: {audio.ProducedFrames:N0}   Consumed: {audio.ConsumedFrames:N0}");
            lines.Add($"Queued packets / PCM frames: {audio.QueuedPackets:N0} / {capture.BufferedFrames:N0}   Dropped: {audio.DroppedPackets:N0} / {audio.DroppedPcmFrames:N0}   Gaps: {audio.Discontinuities:N0}");
            lines.Add($"Current RMS / peak: {audio.FrameRms:P2} / {capture.Peak:P2}   Capture RMS / peak: {audio.SessionRms:P2} / {audio.SessionPeak:P2}");
            if (audio.ProducedFrames > 0)
                lines.Add($"Silent frames (RMS below 0.1%): {(double)audio.SilentFrames / audio.ProducedFrames:P1}");
        }
        if (pipeline is { } voice)
        {
            var wake = voice.WakeReady ? "Ready" : "Inactive";
            if (voice.Sensitivity is { } sensitivity) wake += $" ({sensitivity})";
            lines.Add($"Processed frames: {voice.ProcessedFrames:N0}   Wake detector: {wake}");
            lines.Add($"Wake input frames: {voice.WakeFrames:N0}   Inferences: {voice.WakeInferences:N0}   Detections: {voice.WakeDetections:N0}");
            lines.Add($"VAD speech starts / ends: {voice.SpeechStarts:N0} / {voice.SpeechEnds:N0}   STT requests: {voice.SttRequests:N0}   Chat submissions: {voice.ChatSubmissions:N0}");
        }
        lines.Add($"Last pipeline error: {pipeline?.LastError ?? capture.Error ?? "None"}");
        return string.Join(Environment.NewLine, lines);
    }
}
