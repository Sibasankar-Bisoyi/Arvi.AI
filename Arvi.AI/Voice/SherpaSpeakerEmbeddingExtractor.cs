using System.Buffers.Binary;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using SherpaOnnx;
using SpeechSegment = Arvi.Domain.Audio.SpeechSegment;

namespace Arvi.AI.Voice;

public sealed class SherpaSpeakerEmbeddingExtractor(IApplicationPaths paths) : ISpeakerEmbeddingExtractor, IDisposable
{
    private const string Filename = "campplus.onnx";
    private const string Hash = "53CAB20BA8F2EB2F6E2D89ECC18E88EF3222169B61B4419CBC13666744A4574B";
    internal static readonly SherpaVoiceDetectionModels.Asset[] Assets = [new(Filename, 28281165, Hash)];
    private readonly object _owner = new();
    private SpeakerEmbeddingExtractor? _extractor;
    private bool _disposed;
    private int _active;

    public string ModelIdentity => "campplus-zh-en/" + Hash;
    public int Dimension => 192;

    public Task<bool> CheckAsync(CancellationToken token) => Task.Run(() =>
    {
        try
        {
            using var files = Verify(token);
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or PlatformNotSupportedException) { return false; }
    }, token);

    public async Task<float[]> ExtractAsync(SpeechSegment segment, CancellationToken token)
    {
        if (!SpeakerVerificationService.IsUsable(segment, 64000, 320000))
            throw new ArgumentException("Invalid or insufficient speaker audio.", nameof(segment));
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            throw new InvalidOperationException("Speaker extraction is already active.");
        try { return await Task.Run(() => Extract(segment, token), token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _active, 0); }
    }

    private float[] Extract(SpeechSegment segment, CancellationToken token)
    {
        lock (_owner)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            if (_extractor is null)
            {
                using var files = Verify(token);
                token.ThrowIfCancellationRequested();
                var config = new SpeakerEmbeddingExtractorConfig
                {
                    Model = files.PathFor(Filename), NumThreads = 2, Provider = "cpu"
                };
                _extractor = new(config);
            }
            if (_extractor.Dim != Dimension) throw new InvalidDataException("Unsupported speaker model dimension.");
            token.ThrowIfCancellationRequested();
            using var stream = _extractor.CreateStream();
            var pcm = segment.Pcm.Span;
            var samples = new float[pcm.Length / 2];
            try
            {
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f;
                stream.AcceptWaveform(16000, samples);
                stream.InputFinished();
                token.ThrowIfCancellationRequested();
                if (!_extractor.IsReady(stream)) throw new InvalidDataException("Insufficient speaker audio.");
                var result = _extractor.Compute(stream);
                try
                {
                    token.ThrowIfCancellationRequested();
                    SpeakerVerificationService.Normalize(result, Dimension);
                    return result;
                }
                catch { Array.Clear(result); throw; }
            }
            finally { Array.Clear(samples); }
        }
    }

    private SherpaVoiceDetectionModels.VerifiedFiles Verify(CancellationToken token) =>
        SherpaVoiceDetectionModels.Verify(paths, "SpeakerVerification", Assets, token);

    public void Dispose()
    {
        lock (_owner)
        {
            _disposed = true;
            _extractor?.Dispose();
            _extractor = null;
        }
    }
}
