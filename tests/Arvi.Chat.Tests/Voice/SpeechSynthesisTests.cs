using Arvi.AI.Voice;
using Arvi.Application.Abstractions.Audio;
using Arvi.Domain.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using Arvi.Windows.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Voice;

[TestClass]
public sealed class SpeechSynthesisTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void IncrementalBoundariesPreserveDecimalsAndAbbreviations()
    {
        var buffer = new SpeechTextBuffer();
        Assert.AreEqual(0, buffer.Append("Dr. Rao measured 3.", false).Count());
        CollectionAssert.AreEqual(new[] { "Dr. Rao measured 3.14." }, buffer.Append("14. Next", false).ToArray());
        CollectionAssert.AreEqual(new[] { "Next question?" }, buffer.Append(" question?", true).ToArray());
    }

    [TestMethod]
    public void StreamingUrlIsRemovedEvenWhenTheSchemeSpansChunks()
    {
        var buffer = new SpeechTextBuffer();
        CollectionAssert.AreEqual(new[] { "Hello." }, buffer.Append("Hello. See https", false).ToArray());
        var remainder = buffer.Append("://example.test/path now.", true).ToArray();
        CollectionAssert.AreEqual(new[] { "See now." }, remainder);
    }

    [TestMethod]
    public void ClosingQuoteCannotExtendSegmentPastSynthesisLimit()
    {
        var text = new string('a', SpeechTextBuffer.SegmentLimit - 1) + "!\" Continue.";
        var segments = new SpeechTextBuffer().Append(text, true).ToArray();
        Assert.IsTrue(segments.All(segment => segment.Length <= SpeechTextBuffer.SegmentLimit));
    }

    [TestMethod]
    public void MarkdownAndLongFragmentsAreBounded()
    {
        var buffer = new SpeechTextBuffer();
        CollectionAssert.AreEqual(new[] { "Hello there." }, buffer.Append("# **Hello** [there](https://example.com).\n```cs\nSecret();\n```", true).ToArray());
        var longText = new string('a', 800);
        var segments = new SpeechTextBuffer().Append(longText, true).ToArray();
        Assert.IsTrue(segments.All(value => value.Length <= SpeechTextBuffer.SegmentLimit));
        Assert.AreEqual(longText, string.Concat(segments));
        Assert.ThrowsException<ArgumentException>(() =>
            new SpeechTextBuffer().Append(new string('a', SpeechTextBuffer.InputLimit + 1), true).ToArray());
    }

    [TestMethod]
    public async Task PlaybackQueuePreservesOrderAndStopsBeforeStartingQueuedAudio()
    {
        for (var cycle = 0; cycle < 100; cycle++)
        {
            var fake = new FakeSpeech();
            using var stop = new CancellationTokenSource();
            var cancel = cycle % 2 == 0;
            var run = SpeechOutputSession.RunAsync(fake, fake, ["1", "2", "3"], 1, .8f, _ =>
            {
                if (cancel) stop.Cancel();
            }, stop.Token);
            if (cancel)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => run);
                Assert.AreEqual(0, fake.Played.Count);
            }
            else
            {
                Assert.IsTrue(await run);
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, fake.Played);
            }
        }
    }

    [TestMethod]
    public async Task MissingModelAndInvalidArgumentsAreRejected()
    {
        using var runtime = new SherpaTextToSpeechService(new Paths(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));
        Assert.IsFalse(await runtime.CheckAsync(default));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => runtime.SynthesizeAsync("", 1, default));
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => runtime.SynthesizeAsync("hello", float.NaN, default));
        Assert.IsFalse(new SpeechOutputPreferences(Volume: -1).IsValid);
    }

    [TestMethod, TestCategory("LiveTts")]
    public async Task ActualModelProducesBoundedNonSilentSpeechAtTwoSpeeds()
    {
        var root = Environment.GetEnvironmentVariable("ARVI_TTS_FIXTURES");
        if (root is null) Assert.Inconclusive("Set ARVI_TTS_FIXTURES to the data directory with verified model assets.");
        using var runtime = new SherpaTextToSpeechService(new Paths(root!));
        Assert.IsTrue(await runtime.CheckAsync(default));
        const string phrase = "Hello! I am Arvi, your personal AI assistant. How can I help you today?";
        var first = await runtime.SynthesizeAsync(phrase, 1, default);
        using var stop = new CancellationTokenSource();
        var pending = runtime.SynthesizeAsync(phrase, 1, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        var second = await runtime.SynthesizeAsync(phrase, 1.5f, default);
        foreach (var audio in new[] { first, second })
        {
            Assert.AreEqual(24000, audio.SampleRate);
            Assert.IsTrue(audio.Duration.TotalSeconds is > 0.5 and < 30);
            Assert.IsTrue(audio.Samples.ToArray().Any(value => Math.Abs(value) > .01f));
            TestContext.WriteLine($"Audio {audio.Duration.TotalSeconds:F2}s, processing {audio.ProcessingDuration.TotalSeconds:F2}s.");
        }
        Assert.IsTrue(second.Duration < first.Duration);
    }

    [TestMethod, TestCategory("LivePlayback")]
    public async Task DefaultWindowsEndpointCompletesAndCanStop()
    {
        if (Environment.GetEnvironmentVariable("ARVI_PLAYBACK_LIVE") != "1")
            Assert.Inconclusive("Set ARVI_PLAYBACK_LIVE=1 to test the default render endpoint at zero volume.");
        var playback = new NAudioSpeechPlayback();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await playback.PlayAsync(new(new float[4800], 24000, TimeSpan.Zero, "fixture"), 0, deadline.Token);
        await playback.PlayRecordingAsync(new byte[4800 * 8], new(48000, 2, 32, AudioEncoding.Float), deadline.Token);
        using var recordingStop = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            playback.PlayRecordingAsync(new byte[160000], AudioFormat.Speech, recordingStop.Token));
        await playback.PlayRecordingAsync(new byte[3200], AudioFormat.Speech, deadline.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            playback.PlayAsync(new(new float[120000], 24000, TimeSpan.Zero, "fixture"), 0, stop.Token));
        TestContext.WriteLine($"Cancellation and playback cleanup completed in {watch.Elapsed.TotalMilliseconds:F0}ms from request start.");
        await playback.PlayAsync(new(new float[4800], 24000, TimeSpan.Zero, "fixture"), 0, deadline.Token);
    }

    private sealed record Paths(string DataDirectory) : IApplicationPaths;

    private sealed class FakeSpeech : ITextToSpeechService, IAudioPlaybackService
    {
        public List<int> Played { get; } = [];
        public Task<bool> CheckAsync(CancellationToken token) => Task.FromResult(true);
        public Task<SynthesizedAudio> SynthesizeAsync(string text, float speed, CancellationToken token) =>
            Task.FromResult(new SynthesizedAudio(new[] { (float)int.Parse(text) }, 24000, TimeSpan.Zero, "fixture"));
        public Task PlayAsync(SynthesizedAudio audio, float volume, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Played.Add((int)audio.Samples.Span[0]);
            return Task.CompletedTask;
        }
    }
}
