using System.Buffers.Binary;
using System.Diagnostics;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using SpeechSegment = Arvi.Domain.Audio.SpeechSegment;
using SherpaOnnx;

namespace Arvi.AI.Voice;

public sealed class SherpaSpeechToTextService(IApplicationPaths paths) : ISpeechToTextService, IDisposable
{
    private const string Encoder = "tiny.en-encoder.int8.onnx";
    private const string Decoder = "tiny.en-decoder.int8.onnx";
    private const string Tokens = "tiny.en-tokens.txt";
    internal static readonly SherpaVoiceDetectionModels.Asset[] Assets =
    [
        new(Encoder, 12937772, "0CE578B827C94A961AACB8FA14B02F096504B337E5C94BE37C36238CBE3E8BC6"),
        new(Decoder, 89853865, "06C0E6FF6348D427E51839219D1C886C18CFDF411E629E33F5E1679BFF9C1527"),
        new(Tokens, 835554, "306CD27F03C1A714ECA7108E03D66B7DC042ABE8C258B44C199A7ED9838DD930")
    ];

    private readonly object _lifetime = new();
    private OfflineRecognizer? _recognizer;
    private int _busy;
    private bool _disposed;

    public Task<bool> CheckAsync(CancellationToken token) => Task.Run(() =>
    {
        try
        {
            using var files = Verify(token);
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }, token);

    public async Task<SpeechTranscription> TranscribeAsync(SpeechSegment segment, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (segment.Pcm.Length is 0 or > 960000 || segment.Pcm.Length % 2 != 0)
            throw new ArgumentException("Expected up to 30 seconds of normalized PCM16 audio.", nameof(segment));
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Speech recognition is already processing a command.");

        try { return await Task.Run(() => Recognize(segment, token), token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private SpeechTranscription Recognize(SpeechSegment segment, CancellationToken token)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            var timer = Stopwatch.StartNew();
            _recognizer ??= Load(token);
            token.ThrowIfCancellationRequested();
            using var stream = _recognizer.CreateStream();
            var pcm = segment.Pcm.Span;
            var samples = new float[pcm.Length / 2];
            try
            {
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f;
                token.ThrowIfCancellationRequested();
                stream.AcceptWaveform(16000, samples);
                _recognizer.Decode(stream);
                token.ThrowIfCancellationRequested();
                return new(stream.Result.Text.Trim(), segment.Duration, timer.Elapsed, "whisper-tiny.en-int8", "en");
            }
            finally { Array.Clear(samples); }
        }
    }

    private OfflineRecognizer Load(CancellationToken token)
    {
        using var files = Verify(token);
        token.ThrowIfCancellationRequested();
        var config = new OfflineRecognizerConfig();
        config.ModelConfig.Whisper.Encoder = files.PathFor(Encoder);
        config.ModelConfig.Whisper.Decoder = files.PathFor(Decoder);
        config.ModelConfig.Tokens = files.PathFor(Tokens);
        config.ModelConfig.NumThreads = 2;
        config.ModelConfig.Provider = "cpu";
        return new OfflineRecognizer(config);
    }

    private SherpaVoiceDetectionModels.VerifiedFiles Verify(CancellationToken token) =>
        SherpaVoiceDetectionModels.Verify(paths, "SpeechRecognition", Assets, token);

    public void Dispose()
    {
        lock (_lifetime)
        {
            _disposed = true;
            _recognizer?.Dispose();
            _recognizer = null;
        }
    }
}
