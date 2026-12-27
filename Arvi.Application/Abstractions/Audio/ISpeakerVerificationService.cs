using Arvi.Domain.Audio;

namespace Arvi.Application.Abstractions.Audio;

public enum SpeakerDecision { Matched, NotMatched, InsufficientSpeech, ProfileUnavailable, ModelUnavailable, Cancelled, Faulted }

public sealed record SpeakerResult(SpeakerDecision Decision, double? Similarity, double Threshold, TimeSpan ProcessingTime);

public interface ISpeakerVerificationService
{
    Task<bool> CheckModelAsync(CancellationToken token);
    Task<bool> HasProfileAsync(CancellationToken token);
    Task EnrollAsync(Func<int, CancellationToken, Task<SpeechSegment>> capture, bool replace, CancellationToken token);
    Task<SpeakerResult> VerifyAsync(SpeechSegment segment, CancellationToken token);
    Task DeleteAsync(CancellationToken token);
}

public interface ISpeakerEmbeddingExtractor
{
    string ModelIdentity { get; }
    int Dimension { get; }
    Task<bool> CheckAsync(CancellationToken token);
    Task<float[]> ExtractAsync(SpeechSegment segment, CancellationToken token);
}

// Profile reads return caller-owned vectors. Implementations must protect vectors before persistence.
public interface IVoiceProfileStore
{
    Task<float[]?> LoadAsync(string model, int dimension, CancellationToken token);
    Task SaveAsync(string model, float[] template, bool replace, CancellationToken token);
    Task DeleteAsync(CancellationToken token);
}
