namespace Arvi.Domain.Audio;

public sealed record AudioDevice(string Id, string Name, bool Available, bool IsDefault);
public enum AudioCaptureState { Disabled, Stopped, Starting, Capturing, Stopping, Muted, DeviceUnavailable, Faulted }
public enum AudioEncoding { Pcm, Float }

public readonly record struct AudioFormat(int SampleRate, int Channels, int BitsPerSample, AudioEncoding Encoding)
{
    public static AudioFormat Speech { get; } = new(16000, 1, 16, AudioEncoding.Pcm);
    public int BlockAlign => Channels * (BitsPerSample / 8);
}

// Each payload belongs to the recipient. Sequence gaps and Discontinuity indicate lost audio.
public sealed record AudioFrame(long Sequence, ReadOnlyMemory<byte> Pcm, bool Discontinuity);
public sealed record AudioCaptureStatus(AudioCaptureState State, string? Error = null, double Peak = 0,
    long DroppedFrames = 0, int BufferedFrames = 0, AudioCaptureMetrics? Metrics = null);

public sealed record AudioCaptureMetrics(string? EndpointId, string? EndpointName, AudioFormat? NativeFormat,
    long DataCallbacks, long InputBytes, long ProducedFrames, long ConsumedFrames, int QueuedPackets,
    long DroppedPackets, long DroppedPcmFrames, long Discontinuities,
    double FrameRms, double SessionRms, double SessionPeak, long SilentFrames);
