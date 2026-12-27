using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;
using SherpaOnnx;

namespace Arvi.AI.Voice;

public sealed class SherpaVoiceDetectionModels(IApplicationPaths paths) : IVoiceDetectionModels
{
    private const string Encoder = "encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx";
    private const string Decoder = "decoder-epoch-13-avg-2-chunk-16-left-64.onnx";
    private const string Joiner = "joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx";
    private const string Tokens = "tokens.txt";
    private const string Silero = "silero_vad.onnx";
    private const string Label = "HEY_ARVI";
    private const string Pronunciations = "HH EY1 AA1 R V IY0 @HEY_ARVI\nHH EY1 AA1 R V IY1 @HEY_ARVI\n";

    internal static readonly Asset[] WakeAssets =
    [
        new(Encoder, 4599656, "408BBD740838C42D5BF6D1C5B80B3C88B616C7860B92D980328B5B068C76AE48"),
        new(Decoder, 759829, "63A22DD60F40FFF082AC3E09AFA507F6787DA36DF76DED2FBE145FA233E22C21"),
        new(Joiner, 86629, "190D4067B4CC20B72A42A1916E69D92052000FB7051A427EBB1BC72A69207DC1"),
        new(Tokens, 1928, "2D3F32311F9B692B964DA3C90E830258D3E78E013CB0C992DBFB15CD5A1A71B0")
    ];
    internal static readonly Asset[] VadAssets =
        [new(Silero, 643854, "9E2449E1087496D8D4CABA907F23E0BD3F78D91FA552479BB9C23AC09CBB1FD6")];

    public VoiceModelStatus Check(CancellationToken token = default)
    {
        if (!Supported) return new(false, false, "Voice detection requires Windows x64.");
        var wake = CheckAssets(WakeAssets, token);
        var vad = CheckAssets(VadAssets, token);
        return new(wake, vad, wake && vad
            ? "Hey Arvi and Silero models verified."
            : $"Local model files missing or invalid. Wake model: {(wake ? "ready" : "unavailable")}. Silero: {(vad ? "ready" : "unavailable")}.");
    }

    public IWakeWordDetector OpenWakeWord(WakeSensitivity sensitivity, CancellationToken token)
    {
        var threshold = sensitivity switch
        {
            WakeSensitivity.Low => 0.40f,
            WakeSensitivity.Medium => 0.25f,
            WakeSensitivity.High => 0.15f,
            _ => throw new ArgumentOutOfRangeException(nameof(sensitivity))
        };
        using var files = Verify(WakeAssets, token);
        var config = new KeywordSpotterConfig
        {
            KeywordsThreshold = threshold,
            KeywordsBuf = Pronunciations,
            KeywordsBufSize = Encoding.UTF8.GetByteCount(Pronunciations)
        };
        config.ModelConfig.Transducer.Encoder = files.PathFor(Encoder);
        config.ModelConfig.Transducer.Decoder = files.PathFor(Decoder);
        config.ModelConfig.Transducer.Joiner = files.PathFor(Joiner);
        config.ModelConfig.Tokens = files.PathFor(Tokens);
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Provider = "cpu";
        return new WakeDetector(new KeywordSpotter(config));
    }

    public IVoiceActivityDetector OpenVad(float threshold, CancellationToken token)
    {
        if (threshold is not (>= 0.1f and <= 0.9f))
            throw new ArgumentOutOfRangeException(nameof(threshold));
        using var files = Verify(VadAssets, token);
        var config = new VadModelConfig { SampleRate = 16000, NumThreads = 1, Provider = "cpu" };
        config.SileroVad.Model = files.PathFor(Silero);
        config.SileroVad.WindowSize = 512;
        config.SileroVad.Threshold = threshold;
        config.SileroVad.MinSpeechDuration = 0.032f;
        config.SileroVad.MinSilenceDuration = 0.1f;
        return new SileroDetector(new VoiceActivityDetector(config, 32));
    }

    private static bool Supported => OperatingSystem.IsWindows() &&
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;

    private bool CheckAssets(Asset[] assets, CancellationToken token)
    {
        try { using var files = Verify(assets, token); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { return false; }
    }

    private VerifiedFiles Verify(Asset[] assets, CancellationToken token) =>
        Verify(paths, "Voice", assets, token);

    internal static VerifiedFiles Verify(IApplicationPaths paths, string subdirectory, Asset[] assets, CancellationToken token)
    {
        if (!Supported) throw new PlatformNotSupportedException("Voice detection requires Windows x64.");
        if (!Path.IsPathFullyQualified(paths.DataDirectory))
            throw new InvalidDataException("The application data directory is unavailable.");
        var models = Path.Combine(paths.DataDirectory, "Models");
        var folder = Path.Combine(models, subdirectory);
        foreach (var directory in new[] { models, folder })
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Voice model directories must be local directories.");
        }

        var result = new VerifiedFiles(folder);
        try
        {
            foreach (var asset in assets)
            {
                token.ThrowIfCancellationRequested();
                var path = result.PathFor(asset.Name);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Voice model links are unsupported.");
                var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                result.Streams.Add(stream);
                if (stream.Length != asset.Size || !string.Equals(Convert.ToHexString(SHA256.HashData(stream)), asset.Digest,
                    StringComparison.Ordinal))
                    throw new InvalidDataException("Voice model integrity check failed.");
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal sealed record Asset(string Name, long Size, string Digest);
    internal sealed class VerifiedFiles(string folder) : IDisposable
    {
        public List<FileStream> Streams { get; } = [];
        public string PathFor(string name) => Path.Combine(folder, name);
        public void Dispose()
        {
            foreach (var stream in Streams) stream.Dispose();
        }
    }

    private static void Decode(AudioFrame frame, Span<float> samples)
    {
        if (frame.Pcm.Length != 640) throw new ArgumentException("Expected a normalized 20 ms audio frame.", nameof(frame));
        var pcm = frame.Pcm.Span;
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f;
    }

    private sealed class WakeDetector : IWakeWordDetector
    {
        private readonly KeywordSpotter _spotter;
        private readonly OnlineStream _stream;
        private readonly float[] _samples = new float[320];
        public long InferenceCount { get; private set; }

        public WakeDetector(KeywordSpotter spotter)
        {
            _spotter = spotter;
            try { _stream = spotter.CreateStream(); }
            catch { spotter.Dispose(); throw; }
        }

        public bool Accept(AudioFrame frame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (frame.Discontinuity) Reset();
            Decode(frame, _samples);
            _stream.AcceptWaveform(16000, _samples);
            while (_spotter.IsReady(_stream))
            {
                token.ThrowIfCancellationRequested();
                _spotter.Decode(_stream);
                InferenceCount++;
                if (_spotter.GetResult(_stream).Keyword != Label) continue;
                Reset();
                return true;
            }
            return false;
        }

        public void Reset() => _spotter.Reset(_stream);
        public void Dispose()
        {
            Array.Clear(_samples);
            try { _stream.Dispose(); }
            finally { _spotter.Dispose(); }
        }
    }

    private sealed class SileroDetector(VoiceActivityDetector detector) : IVoiceActivityDetector
    {
        private readonly float[] _samples = new float[320];
        private readonly float[] _window = new float[512];
        private int _used;
        private bool _speaking;

        public bool Accept(AudioFrame frame, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (frame.Discontinuity) Reset();
            Decode(frame, _samples);
            var remaining = _samples.AsSpan();
            while (!remaining.IsEmpty)
            {
                var count = Math.Min(remaining.Length, _window.Length - _used);
                remaining[..count].CopyTo(_window.AsSpan(_used));
                _used += count;
                remaining = remaining[count..];
                if (_used != _window.Length) continue;
                detector.AcceptWaveform(_window);
                _used = 0;
                _speaking = detector.IsSpeechDetected();
                while (!detector.IsEmpty()) detector.Pop();
            }
            return _speaking;
        }

        public void Reset()
        {
            detector.Reset();
            _used = 0;
            _speaking = false;
            Array.Clear(_window);
            Array.Clear(_samples);
        }

        public void Dispose()
        {
            Array.Clear(_window);
            Array.Clear(_samples);
            detector.Dispose();
        }
    }
}
