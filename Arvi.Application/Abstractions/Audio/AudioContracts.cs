using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

namespace Arvi.Application.Abstractions.Audio;

public interface IAudioDeviceService
{
    event EventHandler? DevicesChanged;
    Task<IReadOnlyList<AudioDevice>> ListAsync(CancellationToken token = default);
}

public interface IMicrophoneCaptureService
{
    AudioCaptureStatus Status { get; }
    Task ConfigureAsync(MicrophonePreferences preferences, CancellationToken token = default);
    Task StartAsync(CancellationToken token = default);
    Task StopAsync();
    // A single consumer drains the current session. Reader cancellation ends enumeration. Capture has a separate lifetime.
    // Inspect the reader token for caller cancellation and Status for the capture outcome.
    IAsyncEnumerable<AudioFrame> ReadFramesAsync(CancellationToken token = default);
}

public interface IAudioFormatConverter
{
    // One converter instance per capture session. The callback receives an independent frame.
    void Convert(ReadOnlySpan<byte> input, Action<byte[]> publish);
    void Reset();
}
