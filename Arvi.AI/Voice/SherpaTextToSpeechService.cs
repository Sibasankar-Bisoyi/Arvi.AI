using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using SherpaOnnx;

namespace Arvi.AI.Voice;

public sealed class SherpaTextToSpeechService(IApplicationPaths paths) : ITextToSpeechService, IDisposable
{
    public const string ModelId = "kokoro-int8-en-v0_19";
    private const string Folder = "SpeechSynthesis";
    private const string Model = "model.int8.onnx";
    private const string Voices = "voices.bin";
    private const string Tokens = "tokens.txt";
    internal static readonly SherpaVoiceDetectionModels.Asset[] Assets =
    [
        new(Model, 134186977, "E0530C5031C03C5DC957EDFC6D72582C2246E9B4566643FF67EEB03610C11641"),
        new(Voices, 5755904, "A372C67B056EF0B695C375D39B99630D23FB07AD4C8D87AA32A19A62FCA523AD"),
        new(Tokens, 1078, "4F31C71282D14AF4E926CD12462078FE9D20D00C589E63FE2750A8F56D6D7F7B")
    ];
    private readonly object _lifetime = new();
    private OfflineTts? _model;
    private bool _disposed;
    private int _busy;

    public Task<bool> CheckAsync(CancellationToken token) => Task.Run(() =>
    {
        try
        {
            using var verified = Verify(token);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or PlatformNotSupportedException) { return false; }
    }, token);

    public async Task<SynthesizedAudio> SynthesizeAsync(string text, float speed, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > SpeechTextBuffer.SegmentLimit ||
            text.Contains('\0') || speed is not (>= 0.5f and <= 2f))
            throw new ArgumentException("Invalid speech segment or speed.");
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Speech synthesis is already running.");
        try { return await Task.Run(() => Generate(text, speed, token), token).ConfigureAwait(false); }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private SynthesizedAudio Generate(string text, float speed, CancellationToken token)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            var timer = Stopwatch.StartNew();
            _model ??= Load(token);
            token.ThrowIfCancellationRequested();
            var audio = _model.GenerateWithCallback(text, speed, 0, (_, _) => token.IsCancellationRequested ? 0 : 1);
            token.ThrowIfCancellationRequested();
            var samples = audio.Samples;
            if (audio.SampleRate != 24000 || samples.Length is 0 or > 1440000)
                throw new InvalidDataException("Unexpected synthesis output.");
            return new(samples, audio.SampleRate, timer.Elapsed, ModelId);
        }
    }

    private OfflineTts Load(CancellationToken token)
    {
        using var verified = Verify(token);
        var config = new OfflineTtsConfig();
        config.Model.Kokoro.Model = verified.PathFor(Model);
        config.Model.Kokoro.Voices = verified.PathFor(Voices);
        config.Model.Kokoro.Tokens = verified.PathFor(Tokens);
        config.Model.Kokoro.DataDir = verified.PathFor("espeak-ng-data");
        config.Model.NumThreads = 2;
        config.Model.Provider = "cpu";
        token.ThrowIfCancellationRequested();
        return new OfflineTts(config);
    }

    private SherpaVoiceDetectionModels.VerifiedFiles Verify(CancellationToken token)
    {
        var verified = SherpaVoiceDetectionModels.Verify(paths, Folder, Assets, token);
        try
        {
            var root = verified.PathFor("espeak-ng-data");
            var rows = new List<string>();
            Visit(new DirectoryInfo(root));
            rows.Sort(StringComparer.Ordinal);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))));
            if (digest != "281C7B8A4E851A798F3B05C06B640FBE57ADFD67BE6070865E31876491086C2F")
                throw new InvalidDataException("Invalid speech pronunciation data.");
            return verified;

            void Visit(DirectoryInfo directory, int depth = 0)
            {
                token.ThrowIfCancellationRequested();
                if (depth > 12 || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Invalid speech model folder.");
                foreach (var item in directory.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new InvalidDataException("Speech model links are unsupported.");
                    if (item is DirectoryInfo child) { Visit(child, depth + 1); continue; }
                    if (item is not FileInfo file || file.Length > 16_000_000 || rows.Count >= 355)
                        throw new InvalidDataException("Unexpected speech model data.");
                    var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                    verified.Streams.Add(stream);
                    rows.Add(Path.GetRelativePath(root, file.FullName).Replace('\\', '/') + ":" +
                        Convert.ToHexString(SHA256.HashData(stream)));
                }
            }
        }
        catch { verified.Dispose(); throw; }
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            _disposed = true;
            _model?.Dispose();
            _model = null;
        }
    }
}
