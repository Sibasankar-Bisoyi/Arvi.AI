using System.Buffers.Binary;
using Arvi.AI.Voice;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using Arvi.Windows.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace Arvi.Chat.Tests.Voice;

[TestClass]
public sealed class SpeakerVerificationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EnrollmentRequiresFiveSamplesAndCancelledReplacementPreservesProfile()
    {
        var backend = new Fake();
        var service = new SpeakerVerificationService(backend, backend);
        var sample = VoiceSample();
        var seen = new List<int>();
        await service.EnrollAsync((index, _) =>
        {
            seen.Add(index);
            return Task.FromResult(sample);
        }, false, default);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5 }, seen);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.EnrollAsync((_, _) =>
        {
            stop.Cancel();
            return Task.FromResult(sample);
        }, true, stop.Token));
        Assert.AreEqual(1, backend.SaveCount);
        Assert.AreEqual(SpeakerDecision.Matched, (await service.VerifyAsync(sample, default)).Decision);
        backend.Current = [0, 1];
        Assert.AreEqual(SpeakerDecision.NotMatched, (await service.VerifyAsync(sample, default)).Decision);
        backend.Current = [float.NaN, 1];
        Assert.AreEqual(SpeakerDecision.Faulted, (await service.VerifyAsync(sample, default)).Decision);
        Assert.AreEqual(SpeakerDecision.InsufficientSpeech,
            (await service.VerifyAsync(new(new byte[640], SpeechEndReason.Silence), default)).Decision);
        await service.DeleteAsync(default);
        Assert.AreEqual(SpeakerDecision.ProfileUnavailable, (await service.VerifyAsync(sample, default)).Decision);
    }

    [TestMethod]
    public async Task DpapiProfilePersistsCiphertextAndRejectsCorruptionAndWrongModels()
    {
        using var root = new TemporaryProfile();
        var store = new DpapiVoiceProfileStore(root);
        var vector = Enumerable.Repeat(.125f, 192).ToArray();
        await store.SaveAsync("model-a", vector, false, default);
        var path = Path.Combine(root.DataDirectory, "Biometrics", "primary.dpapi");
        var encrypted = await File.ReadAllBytesAsync(path);
        var plaintext = System.Runtime.InteropServices.MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();
        Assert.IsTrue(encrypted.AsSpan().IndexOf(plaintext) < 0);
        var reopened = new DpapiVoiceProfileStore(root);
        var restored = await reopened.LoadAsync("model-a", vector.Length, default);
        Assert.IsNotNull(restored);
        CollectionAssert.AreEqual(vector, restored);
        Array.Clear(restored);
        Assert.IsNull(await reopened.LoadAsync("model-b", vector.Length, default));
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync("model-a", vector, false, default));
        CollectionAssert.AreEqual(encrypted, await File.ReadAllBytesAsync(path));
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => reopened.LoadAsync("model-a", vector.Length, default));
        await reopened.DeleteAsync(default);
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod, TestCategory("LiveSpeaker")]
    public async Task CamPlusEnrollmentComparesUnseenAndReplayedSyntheticFixtures()
    {
        var root = Environment.GetEnvironmentVariable("ARVI_SPEAKER_FIXTURES");
        if (root is null) Assert.Inconclusive("Set ARVI_SPEAKER_FIXTURES to the model and local synthetic fixture directory.");
        using var profile = new TemporaryProfile();
        using var extractor = new SherpaSpeakerEmbeddingExtractor(new Paths(root!));
        var service = new SpeakerVerificationService(extractor, new DpapiVoiceProfileStore(profile));
        Assert.IsTrue(await service.CheckModelAsync(default));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cold = await extractor.ExtractAsync(Read(0), default);
        TestContext.WriteLine($"Cold 192-dimensional extraction: {clock.Elapsed.TotalMilliseconds:F0} ms.");
        Assert.AreEqual(192, cold.Length);
        Assert.IsTrue(cold.All(float.IsFinite));
        Array.Clear(cold);
        await service.EnrollAsync((i, _) => Task.FromResult(Read(i - 1)), false, default);
        var restarted = new SpeakerVerificationService(extractor, new DpapiVoiceProfileStore(profile));
        var genuine = await restarted.VerifyAsync(Read(5), default);
        var other = await restarted.VerifyAsync(Read(6), default);
        var replay = await restarted.VerifyAsync(Read(0), default);
        TestContext.WriteLine($"Synthetic same {genuine.Similarity:F3}, other {other.Similarity:F3}, digital replay {replay.Similarity:F3}; warm verification {genuine.ProcessingTime.TotalMilliseconds:F0} ms.");
        Assert.AreEqual(SpeakerDecision.Matched, genuine.Decision);
        Assert.AreEqual(SpeakerDecision.NotMatched, other.Decision);
        Assert.AreEqual(SpeakerDecision.Matched, replay.Decision, "A recording can match; this model does not establish liveness.");
        Assert.AreEqual(SpeakerDecision.Cancelled, (await restarted.VerifyAsync(Read(5), new CancellationToken(true))).Decision);
        Assert.AreEqual(SpeakerDecision.Matched, (await restarted.VerifyAsync(Read(5), default)).Decision);

        var sameSample = Read(5);
        var otherSample = Read(6);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var matched = 0;
        var rejected = 0;
        var cancelled = 0;
        for (var i = 0; i < 150; i++)
        {
            var result = (i % 3) switch
            {
                0 => await restarted.VerifyAsync(sameSample, default),
                1 => await restarted.VerifyAsync(otherSample, default),
                _ => await restarted.VerifyAsync(sameSample, new CancellationToken(true))
            };
            if (result.Decision == SpeakerDecision.Matched) matched++;
            if (result.Decision == SpeakerDecision.NotMatched) rejected++;
            if (result.Decision == SpeakerDecision.Cancelled) cancelled++;
        }
        Assert.AreEqual(50, matched);
        Assert.AreEqual(50, rejected);
        Assert.AreEqual(50, cancelled);
        TestContext.WriteLine($"150 lifecycle requests: {matched} matched, {rejected} rejected, {cancelled} pre-cancelled in {timer.Elapsed.TotalSeconds:F2}s.");
        foreach (var seconds in new[] { 1, 3, 5, 10 })
        {
            var window = new byte[32000 * seconds];
            var pcm = sameSample.Pcm;
            for (var offset = 0; offset < window.Length; offset += pcm.Length)
                pcm.Span[..Math.Min(window.Length - offset, pcm.Length)].CopyTo(window.AsSpan(offset));
            var result = await restarted.VerifyAsync(new(window, SpeechEndReason.Silence), default);
            if (seconds == 1) Assert.AreEqual(SpeakerDecision.InsufficientSpeech, result.Decision);
            else Assert.IsTrue(result.Similarity.HasValue);
            TestContext.WriteLine($"{seconds}s fixture window: {result.Decision}, {result.ProcessingTime.TotalMilliseconds:F0} ms.");
        }

        SpeechSegment Read(int index)
        {
            using var wav = new WaveFileReader(Path.Combine(root!, $"speech-{index}.wav"));
            Assert.AreEqual(16000, wav.WaveFormat.SampleRate);
            Assert.AreEqual(1, wav.WaveFormat.Channels);
            Assert.AreEqual(16, wav.WaveFormat.BitsPerSample);
            var samples = new byte[Math.Min(160000, (int)wav.Length)];
            wav.ReadExactly(samples);
            return new(samples, SpeechEndReason.Silence);
        }
    }

    private static SpeechSegment VoiceSample()
    {
        var bytes = new byte[96000];
        for (var i = 0; i < bytes.Length; i += 2) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i), 1000);
        return new(bytes, SpeechEndReason.Silence);
    }

    private sealed record Paths(string DataDirectory) : IApplicationPaths;

    private sealed class TemporaryProfile : IApplicationPaths, IDisposable
    {
        public string DataDirectory { get; } = Directory.CreateTempSubdirectory("arvi-speaker-test-").FullName;
        public void Dispose() => Directory.Delete(DataDirectory, recursive: true);
    }

    private sealed class Fake : ISpeakerEmbeddingExtractor, IVoiceProfileStore
    {
        private float[]? _stored;
        public string ModelIdentity => "fake";
        public int Dimension => 2;
        public float[] Current { get; set; } = [1, 0];
        public int SaveCount { get; private set; }
        public Task<bool> CheckAsync(CancellationToken token) => Task.FromResult(true);
        public Task<float[]> ExtractAsync(SpeechSegment segment, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Current.ToArray());
        }
        public Task<float[]?> LoadAsync(string model, int dimension, CancellationToken token) => Task.FromResult(_stored?.ToArray());
        public Task SaveAsync(string model, float[] template, bool replace, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            SaveCount++;
            _stored = template.ToArray();
            return Task.CompletedTask;
        }
        public Task DeleteAsync(CancellationToken token) { _stored = null; return Task.CompletedTask; }
    }
}
