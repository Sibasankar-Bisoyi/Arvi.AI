using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

namespace Arvi.Application.Services.Voice;

public sealed class SpeechSegmenter
{
    private const int FrameBytes = 640;
    private const int PreRollFrames = 15;
    private const int MinimumSpeechFrames = 13;
    private readonly Queue<ReadOnlyMemory<byte>> _preRoll = new(PreRollFrames);
    private readonly byte[] _audio;
    private readonly int _silenceFrames;
    private int _length, _voiced, _silent, _lastSpeechOffset;
    public bool HasSpeech => _voiced >= MinimumSpeechFrames;

    public SpeechSegmenter(VoiceDetectionPreferences preferences)
    {
        if (!preferences.IsValid) throw new ArgumentException("Invalid speech detection settings.", nameof(preferences));
        _audio = new byte[preferences.MaximumSpeechMs / 20 * FrameBytes];
        _silenceFrames = (preferences.SilenceMs + 19) / 20;
    }

    public SpeechSegment? Accept(AudioFrame frame, bool speech)
    {
        if (frame.Pcm.Length != FrameBytes) throw new ArgumentException("Expected a 20 ms PCM frame.", nameof(frame));
        if (frame.Discontinuity) Reset();
        if (_length == 0 && !speech)
        {
            if (_preRoll.Count == PreRollFrames) _preRoll.Dequeue();
            _preRoll.Enqueue(frame.Pcm);
            return null;
        }

        if (_length == 0)
        {
            foreach (var previous in _preRoll) Append(previous);
            _preRoll.Clear();
        }
        Append(frame.Pcm);
        if (speech)
        {
            _voiced++;
            _lastSpeechOffset = _length;
            _silent = 0;
        }
        else _silent++;

        if (_length == _audio.Length) return Complete(SpeechEndReason.MaximumDuration);
        if (_silent >= _silenceFrames) return Complete(SpeechEndReason.Silence);
        return null;
    }

    private void Append(ReadOnlyMemory<byte> pcm)
    {
        pcm.Span.CopyTo(_audio.AsSpan(_length));
        _length += FrameBytes;
    }

    public SpeechSegment? Complete(SpeechEndReason reason)
    {
        var completed = HasSpeech ? new SpeechSegment(_audio.AsMemory(0, _lastSpeechOffset).ToArray(), reason) : null;
        Reset();
        return completed;
    }

    public void Reset()
    {
        _preRoll.Clear();
        Array.Clear(_audio, 0, _length);
        _length = _voiced = _silent = _lastSpeechOffset = 0;
    }
}
