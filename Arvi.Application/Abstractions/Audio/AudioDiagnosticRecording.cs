using Arvi.Domain.Audio;

namespace Arvi.Application.Abstractions.Audio;

public interface IAudioDiagnosticCapture
{
    Task<AudioDiagnosticRecording> RecordAsync(CancellationToken stop, CancellationToken token);
}

public interface IAudioDiagnosticPlayback
{
    Task PlayRecordingAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, CancellationToken token);
}

public sealed class AudioDiagnosticRecording(AudioFormat originalFormat) : IDisposable
{
    public const int MaximumSeconds = 30;
    public const int FrameBytes = 640;
    private readonly byte[] _original = new byte[MaximumSeconds * originalFormat.SampleRate * originalFormat.BlockAlign];
    private readonly byte[] _normalized = new byte[MaximumSeconds * 32000];
    private readonly long[] _sequences = new long[MaximumSeconds * 50];
    private readonly bool[] _gaps = new bool[MaximumSeconds * 50];
    private int _originalLength, _frames;

    public AudioFormat OriginalFormat { get; } = originalFormat;
    public ReadOnlyMemory<byte> Original => _original.AsMemory(0, _originalLength / OriginalFormat.BlockAlign * OriginalFormat.BlockAlign);
    public ReadOnlyMemory<byte> Normalized => _normalized.AsMemory(0, _frames * FrameBytes);
    public AudioCaptureStatus? CaptureStatus { get; set; }
    public int FrameCount => _frames;

    public void AddOriginal(ReadOnlySpan<byte> payload)
    {
        var count = Math.Min(payload.Length, _original.Length - _originalLength);
        payload[..count].CopyTo(_original.AsSpan(_originalLength));
        _originalLength += count;
    }

    public void AddFrame(AudioFrame frame)
    {
        if (_frames == _gaps.Length) return;
        frame.Pcm.Span.CopyTo(_normalized.AsSpan(_frames * FrameBytes, FrameBytes));
        _sequences[_frames] = frame.Sequence;
        _gaps[_frames++] = frame.Discontinuity;
    }

    public AudioFrame GetFrame(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _frames);
        return new(_sequences[index], _normalized.AsMemory(index * FrameBytes, FrameBytes), _gaps[index]);
    }

    public void Dispose()
    {
        Array.Clear(_original);
        Array.Clear(_normalized);
        Array.Clear(_gaps);
        Array.Clear(_sequences);
        _frames = _originalLength = 0;
    }
}
