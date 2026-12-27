using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

namespace Arvi.Application.Services.Voice;

public static class AudioDiagnosticReplay
{
    public static string Describe(AudioDiagnosticRecording recording, CancellationToken token)
    {
        var capture = recording.CaptureStatus;
        return $"Original {Format(recording.OriginalFormat)}\n{Measure(recording.Original.Span, recording.OriginalFormat, token)}\n" +
            $"Normalized {Format(AudioFormat.Speech)}\n{Measure(recording.Normalized.Span, AudioFormat.Speech, token)}\n" +
            $"Dropped native packets / PCM frames {capture?.Metrics?.DroppedPackets ?? 0} / {capture?.Metrics?.DroppedPcmFrames ?? 0}   " +
            $"Observed queue discontinuities {capture?.Metrics?.Discontinuities ?? 0}";
    }

    public static string Wake(AudioDiagnosticRecording recording, IVoiceDetectionModels models, WakeSensitivity sensitivity,
        CancellationToken token)
    {
        using var wake = models.OpenWakeWord(sensitivity, token);
        var timer = Stopwatch.StartNew();
        var hits = new List<string>();
        var first = recording.GetFrame(0).Sequence;
        for (var index = 0; index < recording.FrameCount; index++)
        {
            var frame = recording.GetFrame(index);
            if (wake.Accept(frame, token))
                hits.Add($"Hey Arvi reported at {(frame.Sequence - first + 1) * 0.020:F2}s");
        }
        return $"Wake test · {sensitivity} · {hits.Count} detections · {wake.InferenceCount} decodes · {timer.Elapsed.TotalMilliseconds:F0} ms processing\n" +
            (hits.Count == 0 ? "No wake detected." : string.Join('\n', hits)) + "\nDetection confidence unavailable in the installed binding.";
    }

    public static string Vad(AudioDiagnosticRecording recording, IVoiceDetectionModels models,
        VoiceDetectionPreferences preferences, CancellationToken token)
    {
        using var vad = models.OpenVad(preferences.VadThreshold, token);
        var segmenter = new SpeechSegmenter(preferences);
        var timer = Stopwatch.StartNew();
        var segments = new List<string>();
        var first = recording.GetFrame(0).Sequence;
        long lastSpeech = first;

        void DescribeSegment(SpeechSegment segment)
        {
            try
            {
                var end = (lastSpeech - first + 1) * 0.020;
                segments.Add($"Speech segment {end - segment.Duration.TotalSeconds:F2}–{end:F2}s (includes retained pre-roll)\n" +
                    Measure(segment.Pcm.Span, AudioFormat.Speech, token));
            }
            finally
            {
                if (MemoryMarshal.TryGetArray(segment.Pcm, out var bytes)) bytes.AsSpan().Clear();
            }
        }

        try
        {
            for (var index = 0; index < recording.FrameCount; index++)
            {
                var frame = recording.GetFrame(index);
                var speech = vad.Accept(frame, token);
                if (speech) lastSpeech = frame.Sequence;
                if (segmenter.Accept(frame, speech) is { } segment) DescribeSegment(segment);
            }
            if (segmenter.Complete(SpeechEndReason.MaximumDuration) is { } last)
                DescribeSegment(last);
            return $"VAD · {segments.Count} segments · " +
                $"{timer.Elapsed.TotalMilliseconds:F0} ms processing\n" +
                (segments.Count == 0 ? "No complete speech detected." : string.Join("\n\n", segments)) +
                "\nConfidence scores unavailable in the installed binding.";
        }
        finally { segmenter.Reset(); }
    }

    public static async Task<string> TranscribeAsync(AudioDiagnosticRecording recording, ISpeechToTextService recognizer,
        ISpeakerVerificationService? speaker, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        var results = new List<string>();
        var start = 0;
        var first = recording.GetFrame(0).Sequence;
        for (var end = 1; end <= recording.FrameCount; end++)
        {
            token.ThrowIfCancellationRequested();
            if (end < recording.FrameCount && !recording.GetFrame(end).Discontinuity) continue;
            var startTime = (recording.GetFrame(start).Sequence - first) * 0.020;
            var endTime = (recording.GetFrame(end - 1).Sequence - first + 1) * 0.020;
            var segment = new SpeechSegment(recording.Normalized.Slice(start * AudioDiagnosticRecording.FrameBytes,
                (end - start) * AudioDiagnosticRecording.FrameBytes), SpeechEndReason.MaximumDuration);
            var label = $"{startTime:F2}–{endTime:F2}s";
            if (speaker is not null && (await speaker.VerifyAsync(segment, token).ConfigureAwait(false)).Decision != SpeakerDecision.Matched)
                results.Add($"{label} · Transcription withheld by speaker verification.");
            else
            {
                var result = await recognizer.TranscribeAsync(segment, token).ConfigureAwait(false);
                var text = string.IsNullOrWhiteSpace(result.Text) ? "No text recognized." : result.Text;
                results.Add($"{label} · Whisper {result.ProcessingDuration.TotalMilliseconds:F0} ms\n{text}");
            }
            start = end;
        }
        return $"Speech recognition · {timer.Elapsed.TotalMilliseconds:F0} ms processing\n" +
            string.Join("\n\n", results) + "\nConfidence scores unavailable in the installed binding.";
    }

    private static string Format(AudioFormat format) =>
        $"{format.SampleRate:N0} Hz · {format.Channels} channels · {format.BitsPerSample}-bit {format.Encoding}";

    internal static string Measure(ReadOnlySpan<byte> bytes, AudioFormat format, CancellationToken token)
    {
        var width = format.BitsPerSample / 8;
        var total = bytes.Length / width;
        var window = format.SampleRate / 50 * format.Channels;
        long clipped = 0, invalid = 0, silent = 0, windows = 0;
        double sum = 0, peak = 0, squares = 0;
        var positiveLimit = format.Encoding == AudioEncoding.Float ? 1 : 1 - Math.ScaleB(1, 1 - format.BitsPerSample);
        for (var index = 0; index < total; index++)
        {
            if (index % window == 0) token.ThrowIfCancellationRequested();
            var data = bytes[(index * width)..];
            var sample = (format.Encoding, width) switch
            {
                (AudioEncoding.Float, _) => BinaryPrimitives.ReadSingleLittleEndian(data),
                (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768d,
                (_, 3) => ((data[0] | data[1] << 8 | data[2] << 16) << 8) / 2147483648d,
                _ => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648d
            };
            if (!double.IsFinite(sample)) { invalid++; sample = 0; }
            if (sample >= positiveLimit || sample <= -1) clipped++;
            peak = Math.Max(peak, Math.Abs(sample));
            squares += sample * sample;
            if ((index + 1) % window != 0) continue;
            windows++;
            if (squares / window < 0.000001) silent++;
            sum += squares;
            squares = 0;
        }
        var rms = total == 0 ? 0 : Math.Sqrt((sum + squares) / total);
        return $"{(double)total / format.SampleRate / format.Channels:F2}s   RMS {Level(rms)}   Peak {Level(peak)}\n" +
            $"Clipped {(total == 0 ? 0 : (double)clipped / total):P2}   Silent 20ms windows {(windows == 0 ? 0 : (double)silent / windows):P1}   Invalid samples {invalid:N0}";
    }

    private static string Level(double amplitude) =>
        $"{amplitude:P2} ({(amplitude == 0 ? "−∞" : (20 * Math.Log10(amplitude)).ToString("F2"))} dBFS)";
}
