namespace Arvi.Application.Abstractions.Audio;

// The caller owns the mono IEEE float samples for the lifetime of playback.
public sealed record SynthesizedAudio(ReadOnlyMemory<float> Samples, int SampleRate, TimeSpan ProcessingDuration,
    string Model)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);
}

public interface ITextToSpeechService
{
    Task<bool> CheckAsync(CancellationToken token);
    Task<SynthesizedAudio> SynthesizeAsync(string text, float speed, CancellationToken token);
}

public interface IAudioPlaybackService
{
    Task<bool> CheckAsync(CancellationToken token) => Task.FromResult(!token.IsCancellationRequested);
    Task PlayAsync(SynthesizedAudio audio, float volume, CancellationToken token);
}
