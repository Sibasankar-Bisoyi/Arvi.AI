using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;

using Microsoft.Extensions.Logging;

namespace Arvi.Application.Services.Voice;

// Explicit tests use the existing capture service. Callbacks run on the worker and must return promptly.
public sealed class VoiceDetectionSession(IMicrophoneCaptureService capture, IVoiceDetectionModels models, ILogger<VoiceDetectionSession>? logger = null)
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(3);
    private int _running;

    public Task RunAsync(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment>? completed, CancellationToken token, TimeProvider? time = null,
        VoicePipelineDiagnostics? diagnostics = null) => Start(preferences, status, completed, token,
            time ?? TimeProvider.System, diagnostics, requireWake: true);

    public Task RunDirectAsync(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment> completed, CancellationToken token, VoicePipelineDiagnostics? diagnostics = null) =>
        Start(preferences with
        {
            Enabled = true,
            InitialSpeechMs = Math.Min(preferences.InitialSpeechMs, 5000),
            MaximumSpeechMs = Math.Min(preferences.MaximumSpeechMs, 10000)
        }, status, completed, token, TimeProvider.System, diagnostics, requireWake: false);

    private Task Start(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment>? completed, CancellationToken token, TimeProvider time,
        VoicePipelineDiagnostics? diagnostics, bool requireWake)
    {
        if (!preferences.IsValid || !preferences.Enabled)
            throw new ArgumentException("Enable voice detection and provide valid settings.", nameof(preferences));
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new InvalidOperationException("A voice detection test is already running.");
        return Task.Run(() => RunCoreAsync(preferences, status, completed, time, token, diagnostics, requireWake));
    }

    private async Task RunCoreAsync(VoiceDetectionPreferences preferences, Action<VoiceDetectionStatus> status,
        Action<SpeechSegment>? completed, TimeProvider time, CancellationToken token,
        VoicePipelineDiagnostics? diagnostics, bool requireWake)
    {
        var ownsCapture = false;
        try
        {
            status(new(VoiceDetectionState.Initializing, "Opening local voice models…"));
            token.ThrowIfCancellationRequested();
            if (capture.Status.State is AudioCaptureState.Starting or AudioCaptureState.Capturing or AudioCaptureState.Stopping)
                throw new InvalidOperationException("Stop the microphone test first.");
            if (requireWake)
            {
                var availability = models.Check(token);
                if (!availability.WakeReady || !availability.VadReady)
                {
                    status(new(VoiceDetectionState.Faulted, availability.Message));
                    return;
                }
            }
            using var wake = requireWake ? models.OpenWakeWord(preferences.Sensitivity, token) : null;
            if (wake is not null) diagnostics?.OpenWake(preferences.Sensitivity);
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
            var listening = !requireWake;
            var collecting = false;
            var started = listening ? time.GetTimestamp() : 0L;
            long? cooldown = null;
            status(listening ? new(VoiceDetectionState.WaitingForSpeech, "Speak now, then pause.") :
                new(VoiceDetectionState.WaitingForWakeWord, "Say Hey Arvi."));

            void ResetCommand()
            {
                segmenter.Reset();
                wakeTail.Clear();
                vad.Reset();
                wake?.Reset();
                if (collecting) diagnostics?.EndSpeech();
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
                        : FrameTimeout;

                    if (listening && remaining <= TimeSpan.Zero)
                    {
                        if (collecting && segmenter.Complete(SpeechEndReason.MaximumDuration) is { } limited)
                            Deliver(limited);
                        else status(new(VoiceDetectionState.TimedOut, requireWake
                            ? "No speech detected before the timeout. Say Hey Arvi to try again."
                            : "No speech detected before the timeout."));
                        ResetCommand();
                        if (!requireWake) return;
                        continue;
                    }

                    pending ??= frames.MoveNextAsync().AsTask();
                    bool next;
                    try { next = await pending.WaitAsync(remaining, time, token).ConfigureAwait(false); }
                    catch (TimeoutException) when (listening) { continue; }
                    catch (TimeoutException)
                    {
                        var captureStatus = capture.Status;
                        var message = captureStatus.Error ?? (captureStatus.Metrics is { } audio
                            ? audio.InputBytes == 0
                                ? "WASAPI supplied no microphone audio. Check the selected input in Windows Sound settings."
                                : "Microphone bytes arrived, but no new PCM frames reached voice detection."
                            : "No new microphone frames reached voice detection.");
                        status(new(VoiceDetectionState.Faulted, message));
                        return;
                    }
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
                    diagnostics?.ProcessFrame();
                    if (frame.Discontinuity)
                    {
                        wakeTail.Clear();
                        if (listening)
                        {
                            ResetCommand();
                            if (!requireWake)
                            {
                                status(new(VoiceDetectionState.Faulted, "Microphone audio was interrupted. Start a new speech test."));
                                return;
                            }
                            status(new(VoiceDetectionState.WaitingForWakeWord, "Audio was interrupted. Say Hey Arvi to try again."));
                            continue;
                        }
                    }

                    if (!listening && wake is not null)
                    {
                        if (cooldown is { } since)
                        {
                            if (time.GetElapsedTime(since).TotalMilliseconds < preferences.CooldownMs) continue;
                            cooldown = null;
                            status(new(VoiceDetectionState.WaitingForWakeWord, "Say Hey Arvi."));
                        }
                        if (wakeTail.Count == 10) wakeTail.Dequeue();
                        wakeTail.Enqueue(frame);
                        var previousInferences = wake.InferenceCount;
                        var detected = wake.Accept(frame, token);
                        diagnostics?.ProcessWakeFrame(wake.InferenceCount - previousInferences, detected);
                        if (!detected) continue;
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
                        if (!requireWake) return;
                    }
                    else if (!collecting && segmenter.HasSpeech)
                    {
                        collecting = true;
                        diagnostics?.StartSpeech();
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
                if (collecting) diagnostics?.EndSpeech();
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
            diagnostics?.CloseWake();
            try { if (ownsCapture) await capture.StopAsync().ConfigureAwait(false); }
            finally { Volatile.Write(ref _running, 0); }
        }
    }
}
