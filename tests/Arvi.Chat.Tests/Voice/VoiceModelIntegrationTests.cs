using Arvi.AI.Voice;
using System.Buffers.Binary;
using Arvi.AI;
using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Services;
using Arvi.Windows.Audio;
using Microsoft.Extensions.DependencyInjection;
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
        Assert.IsTrue(wake.InferenceCount > 0, "Only completed native Decode calls should move the inference count.");
        vad.Reset();
        for (var index = 0; index < 30; index++)
            Assert.IsFalse(vad.Accept(new(sequence++, new byte[640], false), default));
    }

    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("LiveVoiceModels")]
    public async Task DiagnosticReplayUsesLocalModelsAcrossSilenceOffsets()
    {
        var path = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES");
        var stt = Environment.GetEnvironmentVariable("ARVI_STT_FIXTURES");
        if (path is null || stt is null) Assert.Inconclusive("Provide both local model fixture directories.");
        var models = new SherpaVoiceDetectionModels(new Paths(Path.GetFullPath(path!)));
        using var wave = new WaveFileReader(Path.Combine(path!, "phrase.wav"));
        var input = new byte[checked((int)wave.Length)];
        wave.ReadExactly(input);
        using var recognizer = new SherpaSpeechToTextService(new Paths(Path.GetFullPath(stt!)));
        var missed = new List<int>();
        for (var lead = 0; lead <= 3200; lead += 50)
        {
            using var recording = new AudioDiagnosticRecording(AudioFormat.Speech);
            var injected = new byte[(lead * 32 + input.Length + 16000 + 639) / 640 * 640];
            input.CopyTo(injected.AsSpan(lead * 32));
            for (var offset = 0; offset < injected.Length; offset += 640)
                recording.AddFrame(new(offset / 640, injected.AsMemory(offset, 640), false));
            var wake = AudioDiagnosticReplay.Wake(recording, models, WakeSensitivity.High, default);
            if (wake.Contains("No wake detected.", StringComparison.Ordinal)) missed.Add(lead);
            if (lead != 0) continue;
            StringAssert.Contains(AudioDiagnosticReplay.Vad(recording, models, new(), default), "Speech segment");
            StringAssert.Contains((await AudioDiagnosticReplay.TranscribeAsync(recording, recognizer, null, default))
                .ToLowerInvariant(), "weather update");
        }
        TestContext.WriteLine($"Issue #3990 sweep (High, synthetic phrase): {65 - missed.Count}/65 detected. " +
            $"Misses at added lead-in ms: [{string.Join(", ", missed)}].");
    }

    [TestMethod, TestCategory("LiveVoiceModels")]
    public void KeywordSurvivesTheMeasuredMicrophonesAudioConversions()
    {
        var path = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES");
        if (path is null) Assert.Inconclusive("Set ARVI_VOICE_FIXTURES to the local voice model and fixture directory.");
        var models = new SherpaVoiceDetectionModels(new Paths(Path.GetFullPath(path!)));
        var frames = ReadFixture(Path.Combine(path!, "phrase.wav")).ToArray();
        foreach (var format in new[] { new AudioFormat(48000, 2, 32, AudioEncoding.Float), new(16000, 1, 32, AudioEncoding.Float) })
        {
            using var wake = models.OpenWakeWord(WakeSensitivity.Medium, default);
            var converter = new AudioFormatConverter(format);
            var native = new byte[format.SampleRate / 50 * format.BlockAlign];
            var repeat = format.SampleRate / 16000 * format.Channels;
            var hit = false;
            long sequence = 0;
            void Detect(byte[] pcm) => hit |= wake.Accept(new(sequence++, pcm, false), default);

            foreach (var frame in frames)
            {
                for (var sample = 0; sample < 320; sample++)
                {
                    var value = BinaryPrimitives.ReadInt16LittleEndian(frame.Pcm.Span[(sample * 2)..]) / 32768f;
                    for (var copy = 0; copy < repeat; copy++)
                        BinaryPrimitives.WriteSingleLittleEndian(native.AsSpan((sample * repeat + copy) * sizeof(float)), value);
                }
                converter.Convert(native.AsSpan(0, native.Length / 2), Detect);
                converter.Convert(native.AsSpan(native.Length / 2), Detect);
            }
            Assert.IsTrue(hit, $"Native keyword detection failed after conversion from {format}.");
        }
    }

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

    private sealed class FixtureCapture(string? file) : IMicrophoneCaptureService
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
            var frames = file is null
                ? Enumerable.Range(0, 100).Select(i => new AudioFrame(i, new byte[640], false))
                : ReadFixture(file);
            foreach (var frame in frames)
            {
                await Task.Yield();
                if (token.IsCancellationRequested) yield break;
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

    [TestMethod]
    public async Task PipelineDeniesCaptureWithoutConsentAndRejectsInvalidTransitions()
    {
        var settings = new PipelineSettings();
        var capture = new FixtureCapture("must-not-open.wav");
        var fake = new PipelineSpeech();
        var model = new SherpaVoiceDetectionModels(new Paths(Path.GetTempPath()));
        var service = BuildPipeline(settings, capture, model, fake, fake, fake);
        VoiceAssistantStatus? terminal = null;
        await service.RunAsync(new(true), _ => throw new AssertFailedException(),
            (_, _, _) => throw new AssertFailedException(), state => terminal = state, default);
        Assert.AreEqual(VoiceAssistantState.Error, terminal?.State);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
        Assert.IsFalse(service.Running);
        Assert.IsTrue(VoiceAssistantTransitions.Allows(VoiceAssistantState.Generating, VoiceAssistantState.Speaking));
        Assert.IsFalse(VoiceAssistantTransitions.Allows(VoiceAssistantState.Speaking, VoiceAssistantState.Listening));
    }

    [TestMethod, TestCategory("LiveVoicePipeline")]
    public async Task RealWakeVadSttOllamaTtsAndMutedWasapiCompleteInOrder()
    {
        if (Environment.GetEnvironmentVariable("ARVI_PIPELINE_LIVE") != "1")
            Assert.Inconclusive("Set ARVI_PIPELINE_LIVE=1 and configure the local fixture and Ollama roots.");
        var voice = Environment.GetEnvironmentVariable("ARVI_VOICE_FIXTURES")!;
        var stt = Environment.GetEnvironmentVariable("ARVI_STT_FIXTURES")!;
        var tts = Environment.GetEnvironmentVariable("ARVI_TTS_FIXTURES")!;
        var capture = new FixtureCapture(Path.Combine(voice, "phrase.wav"));
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true));
        await new SpeechOutputPreferenceStore(settings).SaveAsync(new(Enabled: true, Volume: 0), default);
        using var recognizer = new SherpaSpeechToTextService(new Paths(stt));
        using var synthesizer = new SherpaTextToSpeechService(new Paths(tts));
        var service = BuildPipeline(settings, capture, new SherpaVoiceDetectionModels(new Paths(voice)), recognizer,
            synthesizer, new NAudioSpeechPlayback());
        var options = new OllamaOptions { BaseAddress = Environment.GetEnvironmentVariable("ARVI_OLLAMA_URL") ?? "http://127.0.0.1:11435" };
        await using var container = new ServiceCollection().AddLocalInference(options).BuildServiceProvider();
        var client = container.GetRequiredService<ILLMClient>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var stages = new List<VoiceAssistantState>();
        var elapsed = Stopwatch.StartNew();
        var submitted = 0;
        await service.RunAsync(new(true, true), async token =>
        {
            Assert.IsTrue((await client.CheckHealthAsync(token)).Available);
        }, async (command, progress, token) =>
        {
            submitted++;
            Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
            StringAssert.Contains(command.ToLowerInvariant(), "weather");
            var reply = new System.Text.StringBuilder();
            await foreach (var chunk in client.StreamAsync(new(options.DefaultModel,
                [new(LLMRole.User, command + " Reply with one short sentence under ten words.")], new(MaxOutputTokens: 64)), token))
            {
                reply.Append(chunk.Content);
                progress(reply.ToString());
                if (chunk.Done) return reply.Length > 0 && chunk.FinishReason != "length";
            }
            return false;
        }, update =>
        {
            lock (stages) stages.Add(update.State);
            TestContext.WriteLine($"{elapsed.Elapsed.TotalMilliseconds:F0} ms {update.State} {update.Message}");
            if (update.State == VoiceAssistantState.Speaking)
                Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
            if (update.State == VoiceAssistantState.Cooldown) service.RequestStop();
        }, deadline.Token);
        Assert.AreEqual(1, submitted);
        var required = new[] { VoiceAssistantState.Waiting, VoiceAssistantState.Listening, VoiceAssistantState.Transcribing,
            VoiceAssistantState.Generating, VoiceAssistantState.Speaking, VoiceAssistantState.Cooldown };
        var previous = -1;
        foreach (var state in required)
        {
            var position = stages.IndexOf(state);
            Assert.IsTrue(position > previous, $"Missing or out-of-order stage: {state}");
            previous = position;
        }
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ControlledVoicePipelineStopsCaptureAndFailsClosed(bool verify, bool reject)
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true));
        await settings.UpsertAsync(new Dictionary<string, string> { ["audio.speaker-verification.enabled"] = verify ? "true" : "false" });
        await new SpeechOutputPreferenceStore(settings).SaveAsync(new(Enabled: true), default);
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture, reject);
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech);
        var submissions = 0;
        var passes = verify ? 1 : 100;
        VoiceAssistantStatus? end = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        for (var i = 0; i < passes; i++)
        await service.RunAsync(new(true, true), _ => Task.CompletedTask, (command, update, token) =>
        {
            submissions++;
            Assert.AreEqual("a command", command);
            Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
            update("First answer. ");
            update("First answer. Second answer.");
            return Task.FromResult(true);
        }, status =>
        {
            end = status;
            if (status.State == VoiceAssistantState.Cooldown) service.RequestStop();
        }, timeout.Token);
        Assert.AreEqual(VoiceAssistantState.Disabled, end?.State);
        Assert.AreEqual(reject ? 0 : passes, submissions);
        Assert.AreEqual(verify ? 1 : 0, speech.Verifications);
        CollectionAssert.AreEqual(reject ? Array.Empty<string>() :
            Enumerable.Range(0, passes).SelectMany(_ => new[] { "First answer.", "Second answer." }).ToArray(), speech.Spoken);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnabledSpeakerFilterDoesNotTranscribeUnavailableOrFaultedProfile(bool profileAvailable)
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true));
        await settings.UpsertAsync(new Dictionary<string, string> { ["audio.speaker-verification.enabled"] = "true" });
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture, profileReady: profileAvailable, speakerFault: true);
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech);
        var submits = 0;
        var observed = new List<VoiceAssistantState>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await service.RunAsync(new(true), _ => Task.CompletedTask, (_, _, _) =>
        {
            submits++;
            return Task.FromResult(true);
        }, update =>
        {
            observed.Add(update.State);
            if (update.State == VoiceAssistantState.Cooldown) service.RequestStop();
        }, timeout.Token);
        Assert.AreEqual(0, submits);
        Assert.AreEqual(0, speech.Transcriptions);
        Assert.AreEqual(profileAvailable ? 1 : 0, speech.Verifications);
        Assert.IsTrue(observed.Contains(profileAvailable ? VoiceAssistantState.Cooldown : VoiceAssistantState.Error));
    }

    [TestMethod]
    public async Task UnrelatedEndpointNotificationDoesNotCancelStartup()
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true, EndpointId: "fixture"));
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture);
        var devices = new PipelineDevice();
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech, devices);
        var waiting = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await service.RunAsync(new(true), _ =>
        {
            devices.Notify();
            return Task.CompletedTask;
        }, (_, _, _) => throw new AssertFailedException("The session should stop before submission."), update =>
        {
            if (update.State != VoiceAssistantState.Waiting) return;
            waiting = true;
            service.RequestStop();
        }, timeout.Token);
        Assert.IsTrue(waiting, "An unrelated refresh should not prevent the selected endpoint from arming.");
    }

    [DataTestMethod]
    [DataRow(null, false)]
    [DataRow("fixture", true)]
    public async Task DefaultChangeOnlyPreventsRearmForDefaultSelection(string? selected, bool expectedWaiting)
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true, EndpointId: selected));
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture);
        var devices = new PipelineDevice();
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech, devices);
        var waiting = false;
        string? error = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await service.RunAsync(new(true), _ =>
        {
            devices.Inventory = [new("fixture", "Fixture", true, false), new("other", "Other", true, true)];
            devices.Notify();
            return Task.CompletedTask;
        }, (_, _, _) => throw new AssertFailedException(), update =>
        {
            if (update.State == VoiceAssistantState.Error) error = update.Message;
            if (update.State != VoiceAssistantState.Waiting) return;
            waiting = true;
            service.RequestStop();
        }, timeout.Token);
        Assert.AreEqual(expectedWaiting, waiting);
        if (!expectedWaiting) StringAssert.Contains(error, "default microphone changed");
    }

    [TestMethod]
    public async Task CancelDuringReadinessNeverStartsCapture()
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true));
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture);
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listened = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var session = service.RunAsync(new(true), async token =>
        {
            waiting.TrySetResult();
            await release.Task.WaitAsync(token);
        }, (_, _, _) => Task.FromResult(false), status =>
        {
            if (status.State != VoiceAssistantState.Waiting) return;
            listened = true;
            service.RequestStop();
        }, timeout.Token);
        await waiting.Task.WaitAsync(timeout.Token);
        service.CancelInteraction();
        release.TrySetResult();
        await session.WaitAsync(timeout.Token);
        Assert.IsFalse(listened, "Cancelling initialization must not proceed to the armed microphone state.");
    }

    [TestMethod]
    public async Task TranscriptReturnedAfterCancellationIsNeverSubmitted()
    {
        var settings = new PipelineSettings();
        await new MicrophonePreferenceStore(settings).SaveAsync(new(Enabled: true));
        var capture = new FixtureCapture(null);
        var speech = new PipelineSpeech(capture);
        var service = BuildPipeline(settings, capture, new PipelineModels(), speech, speech, speech);
        var submits = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await service.RunAsync(new(true), _ => Task.CompletedTask, (_, _, _) =>
        {
            submits++;
            return Task.FromResult(true);
        }, update =>
        {
            if (update.State == VoiceAssistantState.Transcribing) service.CancelInteraction();
            if (update.State == VoiceAssistantState.Cancelling) service.RequestStop();
        }, timeout.Token);
        Assert.AreEqual(1, speech.Transcriptions);
        Assert.AreEqual(0, submits);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
    }

    [TestMethod, TestCategory("LiveTtsBenchmark")]
    public async Task CompareKokoroWithPiperAmyOnTheSameTextAndSpeed()
    {
        var amy = Environment.GetEnvironmentVariable("ARVI_PIPER_BENCHMARK");
        var kokoro = Environment.GetEnvironmentVariable("ARVI_TTS_FIXTURES");
        if (amy is null || kokoro is null) Assert.Inconclusive("Set the local Kokoro and Piper Amy low bundle paths.");
        const string text = "Hello, I am Arvi. How can I help you today?";
        using var voice = new SherpaTextToSpeechService(new Paths(kokoro!));
        for (var i = 0; i < 2; i++)
        {
            var segment = await voice.SynthesizeAsync(text, 1, default);
            TestContext.WriteLine($"Kokoro {(i == 0 ? "cold" : "warm")}: {segment.ProcessingDuration.TotalSeconds:F3}s for {segment.Duration.TotalSeconds:F3}s.");
        }
        var timer = Stopwatch.StartNew();
        var config = new SherpaOnnx.OfflineTtsConfig();
        config.Model.Vits.Model = Path.Combine(amy!, "en_US-amy-low.onnx");
        config.Model.Vits.Tokens = Path.Combine(amy!, "tokens.txt");
        config.Model.Vits.DataDir = Path.Combine(amy!, "espeak-ng-data");
        config.Model.NumThreads = 2;
        config.Model.Provider = "cpu";
        using var piper = new SherpaOnnx.OfflineTts(config);
        var initialization = timer.Elapsed;
        TestContext.WriteLine($"Piper initialization: {initialization.TotalSeconds:F3}s.");
        for (var i = 0; i < 2; i++)
        {
            timer.Restart();
            var generated = piper.Generate(text, 1, 0);
            Assert.IsTrue(generated.Samples.Any(sample => Math.Abs(sample) > .01));
            TestContext.WriteLine($"Piper {(i == 0 ? "first" : "warm")}: {timer.Elapsed.TotalSeconds:F3}s for {(double)generated.Samples.Length / generated.SampleRate:F3}s.");
        }
    }

    private static VoiceAssistantService BuildPipeline(PipelineSettings settings, FixtureCapture capture,
        IVoiceDetectionModels models, ISpeechToTextService stt, ITextToSpeechService tts, IAudioPlaybackService player,
        PipelineDevice? devices = null) =>
        new(new VoiceDetectionSession(capture, models), models, capture, devices ?? new PipelineDevice(),
            new MicrophonePreferenceStore(settings), new VoicePreferenceStore(settings), settings,
            stt as ISpeakerVerificationService ?? new PipelineSpeech(), stt, new SpeechOutputPreferenceStore(settings), tts, player);

    private sealed class PipelineSettings : IUserSettingsRepository
    {
        private readonly Dictionary<string, string> _values = new();
        public Task<string?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(_values);
        public Task UpsertAsync(IReadOnlyDictionary<string, string> values, CancellationToken token = default)
        {
            foreach (var (key, value) in values) _values[key] = value;
            return Task.CompletedTask;
        }
        public Task<bool> RemoveAsync(string key, CancellationToken token = default) => Task.FromResult(_values.Remove(key));
    }

    private sealed class PipelineDevice : IAudioDeviceService
    {
        public event EventHandler? DevicesChanged;
        public IReadOnlyList<AudioDevice> Inventory { get; set; } = [new("fixture", "Fixture", true, true)];
        public void Notify() => DevicesChanged?.Invoke(this, EventArgs.Empty);
        public Task<IReadOnlyList<AudioDevice>> ListAsync(CancellationToken token = default) =>
            Task.FromResult(Inventory);
    }

    private sealed class PipelineModels : IVoiceDetectionModels
    {
        public VoiceModelStatus Check(CancellationToken token = default) => new(true, true, "");
        public IWakeWordDetector OpenWakeWord(WakeSensitivity sensitivity, CancellationToken token) => new Detector();
        public IVoiceActivityDetector OpenVad(float threshold, CancellationToken token) => new Detector();

        private sealed class Detector : IWakeWordDetector, IVoiceActivityDetector
        {
            public bool Accept(AudioFrame frame, CancellationToken token) => frame.Sequence < 30;
            public void Reset() { }
            public void Dispose() { }
        }
    }

    private sealed class PipelineSpeech(FixtureCapture? capture = null, bool reject = false,
        bool profileReady = true, bool speakerFault = false) :
        ISpeechToTextService, ITextToSpeechService, IAudioPlaybackService, ISpeakerVerificationService
    {
        public List<string> Spoken { get; } = [];
        public int Verifications { get; private set; }
        public int Transcriptions { get; private set; }
        public Task<bool> CheckAsync(CancellationToken token) => Task.FromResult(true);
        public Task<bool> CheckModelAsync(CancellationToken token) => Task.FromResult(true);
        public Task<bool> HasProfileAsync(CancellationToken token) => Task.FromResult(profileReady);
        public Task<SpeechTranscription> TranscribeAsync(SpeechSegment segment, CancellationToken token)
        {
            Assert.AreEqual(AudioCaptureState.Stopped, capture?.Status.State);
            Transcriptions++;
            return Task.FromResult(new SpeechTranscription("a command", segment.Duration, TimeSpan.Zero, "fake", "en"));
        }
        public Task<SynthesizedAudio> SynthesizeAsync(string text, float speed, CancellationToken token)
        {
            Assert.AreEqual(AudioCaptureState.Stopped, capture?.Status.State);
            return Task.FromResult(new SynthesizedAudio(new float[1], 24000, TimeSpan.Zero, text));
        }
        public Task PlayAsync(SynthesizedAudio audio, float volume, CancellationToken token)
        {
            Assert.AreEqual(AudioCaptureState.Stopped, capture?.Status.State);
            Spoken.Add(audio.Model);
            return Task.CompletedTask;
        }
        public Task EnrollAsync(Func<int, CancellationToken, Task<SpeechSegment>> capture, bool replace, CancellationToken token) => throw new AssertFailedException();
        public Task<SpeakerResult> VerifyAsync(SpeechSegment segment, CancellationToken token)
        {
            Verifications++;
            var outcome = speakerFault ? SpeakerDecision.Faulted : reject ? SpeakerDecision.NotMatched : SpeakerDecision.Matched;
            return Task.FromResult(new SpeakerResult(outcome, null, .65, TimeSpan.Zero));
        }
        public Task DeleteAsync(CancellationToken token) => throw new AssertFailedException();
    }

    private sealed record Paths(string DataDirectory) : IApplicationPaths;

    [TestMethod]
    public async Task VoiceDiagnosticsNamesMissingFilesWithoutDependingOnCurrentDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "arvi-missing-models-" + Guid.NewGuid().ToString("N"));
        var paths = new Paths(root);
        using var synthesis = new SherpaTextToSpeechService(paths);
        var diagnostics = await new VoiceModelDiagnostics(paths, synthesis).CheckAsync(default);
        Assert.IsTrue(diagnostics.Any(line => line.Contains(Path.Combine(root, "Models"), StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(line => line.Contains("missing silero_vad.onnx", StringComparison.Ordinal)));
        Assert.IsTrue(diagnostics.Any(line => line.Contains("missing campplus.onnx", StringComparison.Ordinal)));
    }

    [TestMethod, TestCategory("LiveInstalledVoiceModels")]
    public async Task WindowsUserInstallationValidatesAllModelsAndNativeRuntime()
    {
        if (Environment.GetEnvironmentVariable("ARVI_INSTALLED_VOICE_LIVE") != "1")
            Assert.Inconclusive("Set ARVI_INSTALLED_VOICE_LIVE=1 after installing the Windows-user voice models.");
        var paths = new Arvi.Infrastructure.Configuration.ApplicationPathProvider();
        using var synthesis = new SherpaTextToSpeechService(paths);
        var diagnostics = await new VoiceModelDiagnostics(paths, synthesis).CheckAsync(default);
        Assert.AreEqual(5, diagnostics.Count(line => line.EndsWith("Pinned model files verified.", StringComparison.Ordinal)),
            string.Join(Environment.NewLine, diagnostics));
        Assert.IsTrue(diagnostics.Any(line => line.StartsWith("Sherpa-ONNX native library loadable.", StringComparison.Ordinal)));
    }
}
