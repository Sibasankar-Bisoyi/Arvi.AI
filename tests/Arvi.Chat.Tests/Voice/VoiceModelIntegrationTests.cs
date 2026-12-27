using Arvi.AI.Voice;
using Arvi.Application.Interfaces;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Arvi.Chat.Tests.Voice;

[TestClass]
public sealed class VoiceModelIntegrationTests
{
    [TestMethod, TestCategory("LiveVoiceModels")]
    public void LocalKeywordAndSileroProcessAnActualPhraseFixture()
    {
        var path = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES");
        if (path is null) Assert.Inconclusive("Set ARVI_VOICE_FIXTURES to a local directory containing Models/Voice and phrase.wav.");
        var models = new SherpaVoiceDetectionModels(new Paths(Path.GetFullPath(path!)));
        var availability = models.Check();
        Assert.IsTrue(availability.WakeReady && availability.VadReady, availability.Message);
        using var wake = models.OpenWakeWord(WakeSensitivity.Medium, default);
        using var vad = models.OpenVad(0.5f, default);
        var spoke = false;
        var found = false;
        long sequence = 0;
        for (var index = 0; index < 30; index++)
        {
            var frame = new AudioFrame(sequence++, new byte[640], false);
            Assert.IsFalse(wake.Accept(frame, default));
            Assert.IsFalse(vad.Accept(frame, default));
        }
        using var wav = new WaveFileReader(Path.Combine(path!, "phrase.wav"));
        Assert.AreEqual(16000, wav.WaveFormat.SampleRate);
        Assert.AreEqual(1, wav.WaveFormat.Channels);
        Assert.AreEqual(16, wav.WaveFormat.BitsPerSample);
        var buffer = new byte[640];
        while (wav.Read(buffer, 0, buffer.Length) > 0)
        {
            var frame = new AudioFrame(sequence++, buffer, false);
            found |= wake.Accept(frame, default);
            spoke |= vad.Accept(frame, default);
        }
        Assert.IsTrue(spoke, "Silero must detect speech in the fixture.");
        Assert.IsTrue(found, "The actual keyword model must detect Hey Arvi in the fixture.");
        vad.Reset();
        for (var index = 0; index < 30; index++)
            Assert.IsFalse(vad.Accept(new(sequence++, new byte[640], false), default));
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("LiveVoiceModels")]
    public async Task RealModelsProduceABoundedCommandSegmentAndReportFixtureResults()
    {
        var fixture = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES");
        if (fixture is null) Assert.Inconclusive("Set ARVI_VOICE_FIXTURES for the local voice model integration test.");
        var root = Path.GetFullPath(fixture!);
        var models = new SherpaVoiceDetectionModels(new Paths(root));

        foreach (var name in new[] { "phrase.wav", "phrase-immediate.wav", "phrase-fast.wav", "negative-similar.wav", "negative-unrelated.wav" })
        {
            var file = Path.Combine(root, name);
            if (!File.Exists(file)) continue;
            using var wake = models.OpenWakeWord(WakeSensitivity.Medium, default);
            using var vad = models.OpenVad(0.5f, default);
            var hits = new List<long>();
            var speechFrames = 0;
            var wakeMilliseconds = 0d;
            var vadMilliseconds = 0d;
            foreach (var frame in ReadFixture(file))
            {
                var watch = Stopwatch.StartNew();
                if (wake.Accept(frame, default)) hits.Add(frame.Sequence * 20);
                wakeMilliseconds += watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                if (vad.Accept(frame, default)) speechFrames++;
                vadMilliseconds += watch.Elapsed.TotalMilliseconds;
            }
            TestContext.WriteLine($"{name}: hits {hits.Count} at [{string.Join(", ", hits)}] ms of input; " +
                $"voice frames {speechFrames}; keyword processing {wakeMilliseconds:F2} ms; VAD {vadMilliseconds:F2} ms.");
        }

        var capture = new FixtureCapture(Path.Combine(root, "phrase.wav"));
        var detector = new VoiceDetectionSession(capture, models);
        SpeechSegment? result = null;
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await detector.RunAsync(new(Enabled: true), _ => { }, completed =>
        {
            result = completed;
            time.Cancel();
        }, time.Token);
        Assert.IsNotNull(result, "The real detector chain did not publish command audio.");
        Assert.AreEqual(SpeechEndReason.Silence, result.Reason);
        Assert.IsTrue(result.Pcm.Length is > 8000 and <= 960000);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
        TestContext.WriteLine($"Completed in-memory command segment: {result.Duration.TotalSeconds:F2} seconds.");
    }

    private static IEnumerable<AudioFrame> ReadFixture(string file)
    {
        using var wav = new WaveFileReader(file);
        long sequence = 0;
        for (var i = 0; i < 30; i++) yield return new(sequence++, new byte[640], false);
        while (true)
        {
            var frame = new byte[640];
            if (wav.Read(frame, 0, frame.Length) == 0) break;
            yield return new(sequence++, frame, false);
        }
        for (var i = 0; i < 60; i++) yield return new(sequence++, new byte[640], false);
    }

    private sealed class FixtureCapture(string file) : IMicrophoneCaptureService
    {
        public AudioCaptureStatus Status { get; private set; } = new(AudioCaptureState.Stopped);
        public Task ConfigureAsync(MicrophonePreferences preferences, CancellationToken token = default) => Task.CompletedTask;
        public Task StartAsync(CancellationToken token = default)
        {
            Status = new(AudioCaptureState.Capturing);
            return Task.CompletedTask;
        }
        public Task StopAsync()
        {
            Status = new(AudioCaptureState.Stopped);
            return Task.CompletedTask;
        }
        public async IAsyncEnumerable<AudioFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            foreach (var frame in ReadFixture(file))
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return frame;
            }
        }
    }

    [TestMethod]
    public void MissingAndTruncatedModelsAreRejectedBeforeNativeLoad()
    {
        var root = Path.Combine(Path.GetTempPath(), "Arvi-voice-model-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var models = new SherpaVoiceDetectionModels(new Paths(root));
            Assert.IsFalse(models.Check().WakeReady);
            var directory = Directory.CreateDirectory(Path.Combine(root, "Models", "Voice"));
            File.WriteAllBytes(Path.Combine(directory.FullName, "silero_vad.onnx"), [1, 2, 3]);
            Assert.IsFalse(models.Check().VadReady);
            if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
                System.Runtime.InteropServices.Architecture.X64)
                Assert.ThrowsException<InvalidDataException>(() => models.OpenVad(0.5f, default));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task SpeechRecognitionRejectsMissingModelAndInvalidAudio()
    {
        using var service = new SherpaSpeechToTextService(new Paths(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
        Assert.IsFalse(await service.CheckAsync(default));
        foreach (var length in new[] { 0, 1, 960002 })
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                service.TranscribeAsync(new(new byte[length], SpeechEndReason.Silence), default));
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            service.TranscribeAsync(new(new byte[640], SpeechEndReason.Silence), new CancellationToken(true)));
    }

    [TestMethod, TestCategory("LiveSpeechRecognition")]
    public async Task ActualSpeechRecognitionRecognizesReferencePhrase()
    {
        var root = Environment.GetEnvironmentVariable("ARVI_STT_FIXTURES");
        if (root is null) Assert.Inconclusive("Set ARVI_STT_FIXTURES to a data root with verified models and phrase.wav.");
        using var service = new SherpaSpeechToTextService(new Paths(root!));
        Assert.IsTrue(await service.CheckAsync(default));
        var pcm = ReadFixture(Path.Combine(root!, "phrase.wav")).SelectMany(frame => frame.Pcm.ToArray()).ToArray();
        for (var i = 0; i < 2; i++)
        {
            var result = await service.TranscribeAsync(new(pcm, SpeechEndReason.Silence), default);
            StringAssert.Contains(result.Text.ToLowerInvariant(), "weather update");
            TestContext.WriteLine($"Pass {i + 1}: {result.AudioDuration.TotalSeconds:F2}s audio, {result.ProcessingDuration.TotalSeconds:F2}s processing.");
        }

        using var cancellation = new CancellationTokenSource();
        var pending = service.TranscribeAsync(new(pcm, SpeechEndReason.Silence), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);

        var voiceRoot = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES");
        if (voiceRoot is not null)
        {
            var capture = new FixtureCapture(Path.Combine(voiceRoot, "phrase.wav"));
            var detector = new VoiceDetectionSession(capture, new SherpaVoiceDetectionModels(new Paths(voiceRoot)));
            SpeechSegment? command = null;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await detector.RunAsync(new(Enabled: true), _ => { }, segment =>
            {
                command = segment;
                stop.Cancel();
            }, stop.Token);
            Assert.IsNotNull(command);
            Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
            var result = await service.TranscribeAsync(command, default);
            StringAssert.Contains(result.Text.ToLowerInvariant(), "weather update");
        }
    }

    private sealed record Paths(string DataDirectory) : IApplicationPaths;
}
