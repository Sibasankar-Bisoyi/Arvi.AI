using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Arvi.Chat.Tests.Voice;

[TestClass]
public sealed class VoiceDetectionTests
{
    private static AudioFrame Frame(byte marker = 0, bool gap = false)
    {
        var bytes = new byte[640];
        bytes[0] = marker;
        return new(0, bytes, gap);
    }

    [TestMethod]
    public void SegmentPreservesPrerollAndPausesButDropsTrailingSilence()
    {
        var segmenter = new SpeechSegmenter(new());
        for (var i = 0; i < 20; i++) Assert.IsNull(segmenter.Accept(Frame(1), false));
        for (var i = 0; i < 7; i++) Assert.IsNull(segmenter.Accept(Frame(2), true));
        for (var i = 0; i < 10; i++) Assert.IsNull(segmenter.Accept(Frame(3), false));
        for (var i = 0; i < 6; i++) Assert.IsNull(segmenter.Accept(Frame(2), true));
        Assert.IsTrue(segmenter.HasSpeech);
        for (var i = 0; i < 39; i++) Assert.IsNull(segmenter.Accept(Frame(4), false));
        var segment = segmenter.Accept(Frame(4), false);
        Assert.IsNotNull(segment);
        Assert.AreEqual(SpeechEndReason.Silence, segment.Reason);
        Assert.AreEqual(38 * 640, segment.Pcm.Length);
        Assert.AreEqual(1, segment.Pcm.Span[0]);
        Assert.AreEqual(2, segment.Pcm.Span[15 * 640]);
        Assert.AreEqual(3, segment.Pcm.Span[22 * 640]);
        segmenter.Reset();
        Assert.AreEqual(1, segment.Pcm.Span[0]);
    }

    [TestMethod]
    public void ShortOrDiscontinuousSpeechCannotLeakAndMaximumIsBounded()
    {
        var segmenter = new SpeechSegmenter(new(MaximumSpeechMs: 1000));
        for (var i = 0; i < 12; i++) segmenter.Accept(Frame(1), true);
        Assert.IsFalse(segmenter.HasSpeech);
        Assert.IsNull(segmenter.Complete(SpeechEndReason.Silence));
        for (var i = 0; i < 30; i++) segmenter.Accept(Frame(1), true);
        Assert.IsNull(segmenter.Accept(Frame(2, gap: true), true));
        for (var i = 0; i < 48; i++) Assert.IsNull(segmenter.Accept(Frame(2), true));
        var segment = segmenter.Accept(Frame(2), true);
        Assert.IsNotNull(segment);
        Assert.AreEqual(SpeechEndReason.MaximumDuration, segment.Reason);
        Assert.AreEqual(32000, segment.Pcm.Length);
        Assert.AreEqual(2, segment.Pcm.Span[0]);
    }

    [TestMethod]
    public async Task MissingModelsFailBeforeStartingTheMicrophone()
    {
        var capture = new Capture();
        var models = new Models { Available = false };
        var session = new VoiceDetectionSession(capture, models);
        VoiceDetectionStatus? status = null;
        await session.RunAsync(new(Enabled: true), value => status = value, null, default);
        Assert.AreEqual(VoiceDetectionState.Faulted, status?.State);
        Assert.AreEqual(0, capture.Starts);
        Assert.ThrowsException<ArgumentException>(() => session.RunAsync(new(Enabled: true, Sensitivity: (WakeSensitivity)9),
            _ => { }, null, default));
    }

    [TestMethod]
    public async Task WakeSuppressedDuringSpeechAndCooldownThenSessionRestarts()
    {
        var capture = new Capture();
        var models = new Models();
        var session = new VoiceDetectionSession(capture, models);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource<SpeechSegment>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var work = session.RunAsync(new(Enabled: true), value =>
        {
            if (value.State == VoiceDetectionState.WaitingForWakeWord) ready.TrySetResult();
        }, segment => completed.TrySetResult(segment), stop.Token);
        await ready.Task.WaitAsync(stop.Token);
        Assert.ThrowsException<InvalidOperationException>(() => session.RunAsync(new(Enabled: true), _ => { }, null, default));
        capture.Frames.Writer.TryWrite(Frame(1));
        for (var i = 0; i < 13; i++) capture.Frames.Writer.TryWrite(Frame(2));
        for (var i = 0; i < 40; i++) capture.Frames.Writer.TryWrite(Frame(0));
        var result = await completed.Task.WaitAsync(stop.Token);
        Assert.AreEqual(14 * 640, result.Pcm.Length);
        capture.Frames.Writer.TryWrite(Frame(1));
        stop.Cancel();
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, models.WakeCalls);
        Assert.AreEqual(1, capture.Stops);
        Assert.AreEqual(2, models.Disposals);
    }

    [TestMethod]
    public async Task TimeoutFiresWithoutMoreFramesAndCanBeCancelled()
    {
        var capture = new Capture();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var terminal = new TaskCompletionSource<VoiceDetectionState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new VoiceDetectionSession(capture, new Models());
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var work = session.RunAsync(new(true, InitialSpeechMs: 1000), value =>
        {
            if (value.State == VoiceDetectionState.WaitingForWakeWord) ready.TrySetResult();
            if (value.State == VoiceDetectionState.TimedOut) timedOut.TrySetResult();
            if (value.State is VoiceDetectionState.Cancelled or VoiceDetectionState.Faulted) terminal.TrySetResult(value.State);
        }, _ => Assert.Fail("Silence should never produce a segment."), stop.Token);
        await ready.Task.WaitAsync(stop.Token);
        capture.Frames.Writer.TryWrite(Frame(1));
        await timedOut.Task.WaitAsync(stop.Token);
        stop.Cancel();
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(VoiceDetectionState.Cancelled, await terminal.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(1, capture.Stops);
    }

    [TestMethod]
    public async Task DirectSpeechUsesVadWithoutOpeningWakeAndStopsAfterOneSegment()
    {
        var capture = new Capture();
        var models = new Models { Available = false };
        var session = new VoiceDetectionSession(capture, models);
        var diagnostics = new VoicePipelineDiagnostics();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var segments = new List<SpeechSegment>();
        var work = session.RunDirectAsync(new(), status =>
        {
            if (status.State == VoiceDetectionState.WaitingForSpeech) ready.TrySetResult();
        }, segments.Add, stop.Token, diagnostics);
        await ready.Task.WaitAsync(stop.Token);
        for (var i = 0; i < 13; i++) capture.Frames.Writer.TryWrite(Frame(2));
        for (var i = 0; i < 40; i++) capture.Frames.Writer.TryWrite(Frame());
        await work.WaitAsync(stop.Token);
        Assert.HasCount(1, segments);
        Assert.AreEqual(SpeechEndReason.Silence, segments[0].Reason);
        Assert.AreEqual(1, capture.Stops);
        Assert.AreEqual(1, models.Disposals);
        var snapshot = diagnostics.Snapshot;
        Assert.AreEqual(53L, snapshot.ProcessedFrames);
        Assert.AreEqual(0L, snapshot.WakeFrames);
        Assert.AreEqual(1L, snapshot.SpeechStarts);
        Assert.AreEqual(1L, snapshot.SpeechEnds);
        Assert.AreEqual(0L, snapshot.ChatSubmissions);
    }

    [TestMethod]
    public async Task DirectSpeechWithNoFramesTimesOutAndReleasesCapture()
    {
        var capture = new Capture();
        var session = new VoiceDetectionSession(capture, new Models());
        var statuses = new List<VoiceDetectionState>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await session.RunDirectAsync(new(InitialSpeechMs: 1000), status => statuses.Add(status.State),
            _ => Assert.Fail("No audio was supplied."), stop.Token);
        Assert.AreEqual(VoiceDetectionState.TimedOut, statuses[^1]);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
    }

    [TestMethod]
    public async Task WakeSessionReportsAStalledCaptureAndClosesIt()
    {
        var capture = new Capture();
        var session = new VoiceDetectionSession(capture, new Models());
        VoiceDetectionStatus? last = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.RunAsync(new(Enabled: true), status => last = status, null, stop.Token);
        Assert.AreEqual(VoiceDetectionState.Faulted, last?.State);
        Assert.AreEqual("No new microphone frames reached voice detection.", last?.Message);
        Assert.AreEqual(AudioCaptureState.Stopped, capture.Status.State);
    }

    [TestMethod]
    public async Task OneHundredExplicitSessionsReleaseBothModelsAndCapture()
    {
        var capture = new Capture();
        var models = new Models();
        var session = new VoiceDetectionSession(capture, models);
        for (var i = 0; i < 100; i++)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await session.RunAsync(new(true), status =>
            {
                if (status.State == VoiceDetectionState.WaitingForWakeWord) stop.Cancel();
            }, null, stop.Token);
        }
        Assert.AreEqual(100, capture.Starts);
        Assert.AreEqual(100, capture.Stops);
        Assert.AreEqual(200, models.Disposals);
    }

    private sealed class Capture : IMicrophoneCaptureService
    {
        public AudioCaptureStatus Status { get; private set; } = new(AudioCaptureState.Stopped);
        public Channel<AudioFrame> Frames { get; } = Channel.CreateUnbounded<AudioFrame>();
        public int Starts, Stops;
        public Task ConfigureAsync(MicrophonePreferences preferences, CancellationToken token = default) => Task.CompletedTask;
        public Task StartAsync(CancellationToken token = default)
        {
            Starts++;
            Status = new(AudioCaptureState.Capturing);
            return Task.CompletedTask;
        }
        public Task StopAsync()
        {
            Stops++;
            Status = new(AudioCaptureState.Stopped);
            return Task.CompletedTask;
        }
        public async IAsyncEnumerable<AudioFrame> ReadFramesAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            await using var frames = Frames.Reader.ReadAllAsync(token).GetAsyncEnumerator();
            while (true)
            {
                bool next;
                try { next = await frames.MoveNextAsync(); }
                catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
                {
                    yield break;
                }
                if (!next || token.IsCancellationRequested) yield break;
                yield return frames.Current;
            }
        }
    }

    private sealed class Models : IVoiceDetectionModels
    {
        public bool Available = true;
        public int WakeCalls, Disposals;
        public VoiceModelStatus Check(CancellationToken token = default) => new(Available, Available, "Models");
        public IWakeWordDetector OpenWakeWord(WakeSensitivity sensitivity, CancellationToken token) =>
            new Detector(this, frame => { WakeCalls++; return frame.Pcm.Span[0] == 1; });
        public IVoiceActivityDetector OpenVad(float threshold, CancellationToken token) =>
            new Detector(this, frame => frame.Pcm.Span[0] == 2);

        private sealed class Detector(Models parent, Func<AudioFrame, bool> detect) : IWakeWordDetector, IVoiceActivityDetector
        {
            public bool Accept(AudioFrame frame, CancellationToken token) => detect(frame);
            public void Reset() { }
            public void Dispose() => parent.Disposals++;
        }
    }
}
