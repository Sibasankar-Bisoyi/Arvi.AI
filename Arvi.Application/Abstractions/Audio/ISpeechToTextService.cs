using Arvi.Domain.Audio;

namespace Arvi.Application.Abstractions.Audio;

public interface ISpeechToTextService
{
    Task<bool> CheckAsync(CancellationToken token);
    Task<SpeechTranscription> TranscribeAsync(SpeechSegment segment, CancellationToken token);
}

public sealed record SpeechTranscription(string Text, TimeSpan AudioDuration, TimeSpan ProcessingDuration,
    string Model, string Language);
