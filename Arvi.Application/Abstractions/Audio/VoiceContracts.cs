using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

namespace Arvi.Application.Abstractions.Audio;

public interface IWakeWordDetector : IDisposable
{
    long InferenceCount => 0;
    bool Accept(AudioFrame frame, CancellationToken token);
    void Reset();
}

public interface IVoiceActivityDetector : IDisposable
{
    bool Accept(AudioFrame frame, CancellationToken token);
    void Reset();
}

public interface IVoiceDetectionModels
{
    VoiceModelStatus Check(CancellationToken token = default);
    IWakeWordDetector OpenWakeWord(WakeSensitivity sensitivity, CancellationToken token);
    IVoiceActivityDetector OpenVad(float threshold, CancellationToken token);
}

public sealed record VoiceModelStatus(bool WakeReady, bool VadReady, string Message);
