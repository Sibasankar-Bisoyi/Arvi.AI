namespace Arvi.Domain.Audio;

public enum VoiceDetectionState
{
    Idle, Initializing, WaitingForWakeWord, WaitingForSpeech, CollectingSpeech, SpeechCompleted, TimedOut, Cancelled, Faulted
}

public enum SpeechEndReason { Silence, MaximumDuration }

public sealed record VoiceDetectionStatus(VoiceDetectionState State, string Message, TimeSpan? SpeechDuration = null);

// A completed result owns its PCM memory independently of the capture and segmentation buffers.
public sealed record SpeechSegment(ReadOnlyMemory<byte> Pcm, SpeechEndReason Reason)
{
    public AudioFormat Format => AudioFormat.Speech;
    public TimeSpan Duration => TimeSpan.FromSeconds(Pcm.Length / 32000d);
}
