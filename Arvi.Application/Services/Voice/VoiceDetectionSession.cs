using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

using Microsoft.Extensions.Logging;

namespace Arvi.Application.Services.Voice;

// Explicit tests use the existing capture service. Callbacks run on the worker and must return promptly.
public sealed class VoiceDetectionSession(IMicrophoneCaptureService capture, IVoiceDetectionModels models, ILogger<VoiceDetectionSession>? logger = null)
{
    private int _running;

    public Task RunAsync(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment>? completed, CancellationToken token, TimeProvider? time = null)
    {
        if (!preferences.IsValid || !preferences.Enabled)
            throw new ArgumentException("Enable voice detection and provide valid settings.", nameof(preferences));
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new InvalidOperationException("A voice detection test is already running.");
        return Task.Run(() => RunCoreAsync(preferences, status, completed, time ?? TimeProvider.System, token));
    }

    private async Task RunCoreAsync(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment>? completed, TimeProvider time, CancellationToken token)
    {
        var ownsCapture = false;
        try
        {
            status(new(VoiceDetectionState.Initializing, "Opening local voice models…"));
            token.ThrowIfCancellationRequested();
            if (capture.Status.State is AudioCaptureState.Starting or AudioCaptureState.Capturing or AudioCaptureState.Stopping)
                throw new InvalidOperationException("Stop the microphone test first.");
            var availability = models.Check(token);
            if (!availability.WakeReady || !availability.VadReady)
            {
                status(new(VoiceDetectionState.Faulted, availability.Message));
                return;
            }
            using var wake = models.OpenWakeWord(preferences.Sensitivity, token);
            using var vad = models.OpenVad(preferences.VadThreshold, token);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            ownsCapture = true;
            await capture.StartAsync(lifetime.Token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (capture.Status.State != AudioCaptureState.Capturing)
            {
                status(new(VoiceDetectionState.Faulted, capture.Status.Error ?? "The microphone is inactive."));
                return;
            }
            var segmenter = new SpeechSegmenter(preferences);
            // Keep only a short decoder lookback for commands that start before the keyword result.
            var wakeTail = new Queue<AudioFrame>(10);
            await using var frames = capture.ReadFramesAsync(lifetime.Token).GetAsyncEnumerator();
            Task<bool>? pending = null;
            var listening = false;
            var collecting = false;
            var started = 0L;
            long? cooldown = null;
            status(new(VoiceDetectionState.WaitingForWakeWord, "Say Hey Arvi."));

            void ResetCommand()
            {
                segmenter.Reset();
                wakeTail.Clear();
                vad.Reset();
                wake.Reset();
                listening = false;
                collecting = false;
                cooldown = time.GetTimestamp();
            }

            void Deliver(SpeechSegment segment)
            {
                token.ThrowIfCancellationRequested();
                completed?.Invoke(segment);
                status(new(VoiceDetectionState.SpeechCompleted,
                    segment.Reason == SpeechEndReason.Silence ? "Speech segment ready." : "Maximum command duration reached.",
                    segment.Duration));
            }

            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var remaining = listening
                        ? TimeSpan.FromMilliseconds(collecting ? preferences.MaximumSpeechMs : preferences.InitialSpeechMs)
                            - time.GetElapsedTime(started)
                        : Timeout.InfiniteTimeSpan;

                    if (listening && remaining <= TimeSpan.Zero)
                    {
                        if (collecting && segmenter.Complete(SpeechEndReason.MaximumDuration) is { } limited)
                            Deliver(limited);
                        else status(new(VoiceDetectionState.TimedOut, "No speech detected before the timeout. Say Hey Arvi to try again."));
                        ResetCommand();
                        continue;
                    }

                    pending ??= frames.MoveNextAsync().AsTask();
                    bool next;
                    try { next = await pending.WaitAsync(remaining, time, token).ConfigureAwait(false); }
                    catch (TimeoutException) { continue; }
                    pending = null;
                    if (token.IsCancellationRequested)
                    {
                        status(new(VoiceDetectionState.Cancelled, "Voice detection stopped."));
                        return;
                    }
                    if (!next)
                    {
                        status(new(VoiceDetectionState.Faulted, capture.Status.Error ?? "The microphone session ended."));
                        return;
                    }
                    var frame = frames.Current;
                    if (frame.Discontinuity)
                    {
                        wake.Reset();
                        wakeTail.Clear();
                        if (listening)
                        {
                            ResetCommand();
                            status(new(VoiceDetectionState.WaitingForWakeWord, "Audio was interrupted. Say Hey Arvi to try again."));
                            continue;
                        }
                    }

                    if (!listening)
                    {
                        if (cooldown is { } since)
                        {
                            if (time.GetElapsedTime(since).TotalMilliseconds < preferences.CooldownMs) continue;
                            cooldown = null;
                            status(new(VoiceDetectionState.WaitingForWakeWord, "Say Hey Arvi."));
                        }
                        if (wakeTail.Count == 10) wakeTail.Dequeue();
                        wakeTail.Enqueue(frame);
                        if (!wake.Accept(frame, token)) continue;
                        listening = true;
                        started = time.GetTimestamp();
                        status(new(VoiceDetectionState.WaitingForSpeech, "Hey Arvi detected. Listening for speech."));
                        foreach (var tail in wakeTail) segmenter.Accept(tail with { Discontinuity = false }, false);
                        wakeTail.Clear();
                        continue;
                    }

                    var speech = vad.Accept(frame, token);
                    var result = segmenter.Accept(frame, speech);
                    if (result is not null)
                    {
                        Deliver(result);
                        ResetCommand();
                    }
                    else if (!collecting && segmenter.HasSpeech)
                    {
                        collecting = true;
                        started = time.GetTimestamp();
                        status(new(VoiceDetectionState.CollectingSpeech, "Speech detected."));
                    }
                }
            }
            finally
            {
                lifetime.Cancel();
                if (pending is not null)
                {
                    try { await pending.ConfigureAwait(false); }
                    catch (OperationCanceledException error) when (error.CancellationToken == lifetime.Token)
                    {
                        logger?.LogDebug(187, "Voice detector drained a cancelled audio read during capture cleanup");
                    }
                }
                segmenter.Reset();
                wakeTail.Clear();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { status(new(VoiceDetectionState.Cancelled, "Voice detection stopped.")); }
        catch (Exception error)
        {
            logger?.LogWarning(188, "Voice detection failed with code {FailureCode}", error.HResult);
            status(new(VoiceDetectionState.Faulted, "Voice detection could not continue. Check the local models and microphone."));
        }
        finally
        {
            try { if (ownsCapture) await capture.StopAsync().ConfigureAwait(false); }
            finally { Volatile.Write(ref _running, 0); }
        }
    }
}
