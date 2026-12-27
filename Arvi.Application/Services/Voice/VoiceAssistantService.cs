using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Domain.Audio;
using Microsoft.Extensions.Logging;

namespace Arvi.Application.Services.Voice;

public enum VoiceAssistantState { Disabled, Initializing, Waiting, Listening, Verifying, Transcribing, Generating, Speaking, Cooldown, Cancelling, Error, Synthesizing }
public sealed record VoiceAssistantStatus(Guid Interaction, VoiceAssistantState State, string Message, long Sequence = 0);

public static class VoiceAssistantTransitions
{
    public static bool Allows(VoiceAssistantState from, VoiceAssistantState to) => from == to || (from, to) switch
    {
        (_, VoiceAssistantState.Cancelling) => true,
        (VoiceAssistantState.Initializing, VoiceAssistantState.Waiting) => true,
        (VoiceAssistantState.Waiting, VoiceAssistantState.Listening) => true,
        (VoiceAssistantState.Listening, VoiceAssistantState.Waiting or VoiceAssistantState.Verifying or VoiceAssistantState.Transcribing) => true,
        (VoiceAssistantState.Verifying, VoiceAssistantState.Transcribing or VoiceAssistantState.Cooldown) => true,
        (VoiceAssistantState.Transcribing, VoiceAssistantState.Generating or VoiceAssistantState.Cooldown) => true,
        (VoiceAssistantState.Generating, VoiceAssistantState.Synthesizing or VoiceAssistantState.Speaking or VoiceAssistantState.Cooldown) => true,
        (VoiceAssistantState.Synthesizing, VoiceAssistantState.Speaking or VoiceAssistantState.Cooldown) => true,
        (VoiceAssistantState.Speaking, VoiceAssistantState.Cooldown) => true,
        _ => false
    };
}

public sealed class VoiceAssistantService(VoiceDetectionSession detector, IVoiceDetectionModels models,
    IMicrophoneCaptureService capture, IAudioDeviceService devices, MicrophonePreferenceStore microphone,
    VoicePreferenceStore wake, IUserSettingsRepository settings, ISpeakerVerificationService speaker,
    ISpeechToTextService transcription, SpeechOutputPreferenceStore outputSettings,
    ITextToSpeechService synthesis, IAudioPlaybackService playback, ILogger<VoiceAssistantService>? logger = null)
{
    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private CancellationTokenSource? _interaction;
    private Guid _sessionId;
    private VoicePipelineDiagnostics _diagnostics = new();
    private string? _microphoneName;
    private AudioCaptureStatus _lastCapture = new(AudioCaptureState.Stopped);
    private bool _listeningStarted;
    public bool Running { get { lock (_gate) return _session is not null; } }
    public (string? Microphone, AudioCaptureStatus Capture, VoicePipelineSnapshot Pipeline) Diagnostics
    {
        get
        {
            lock (_gate)
                return (_microphoneName, _session is not null && _listeningStarted ? capture.Status : _lastCapture,
                    _diagnostics.Snapshot);
        }
    }

    public void RequestStop(string origin = "ExplicitStop")
    {
        lock (_gate)
        {
            if (_session is not { IsCancellationRequested: false } session) return;
            logger?.LogInformation(180, "Voice session {VoiceSession} cancellation requested by {Origin}", _sessionId, origin);
            session.Cancel();
        }
    }
    public void CancelInteraction()
    {
        // Readiness is part of the cancellable start even before an interaction exists.
        lock (_gate)
        {
            if ((_interaction ?? _session) is not { IsCancellationRequested: false } target) return;
            logger?.LogInformation(180, "Voice session {VoiceSession} cancellation requested by {Origin}",
                _sessionId, _interaction is null ? "CancelReadiness" : "CancelInteraction");
            target.Cancel();
        }
    }

    // The chat callback owns admission, conversation targeting and persistence.
    // Its progress values are cumulative snapshots of the same assistant reply.
    public async Task RunAsync(VoiceAssistantPreferences options, Func<CancellationToken, Task> validateChat,
        Func<string, Action<string>, CancellationToken, Task<bool>> submit,
        Action<VoiceAssistantStatus> status, CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var sessionId = Guid.NewGuid();
        lock (_gate)
        {
            if (_session is not null) throw new InvalidOperationException("Voice assistant is already running.");
            _session = session;
            _sessionId = sessionId;
            _diagnostics = new();
            _microphoneName = null;
            _listeningStarted = false;
            _lastCapture = new(AudioCaptureState.Stopped);
        }
        long sequence = 0;
        logger?.LogInformation(181, "Voice session {VoiceSession} created", sessionId);
        void Publish(Guid id, VoiceAssistantState state, string message)
        {
            if (state == VoiceAssistantState.Error) _diagnostics.SetError(message);
            var revision = Interlocked.Increment(ref sequence);
            logger?.LogInformation(182, "Voice session {VoiceSession} interaction {Interaction} sequence {Sequence} entered {State}",
                sessionId, id, revision, (int)state);
            status(new(id, state, message, revision));
        }

        try
        {
            Publish(Guid.Empty, VoiceAssistantState.Initializing, "Checking local voice readiness.");
            if (!options.Enabled || options.CooldownMs is < 300 or > 5000)
                throw new VoiceUnavailableException("Enable voice mode with a valid cooldown first.");
            var mic = await microphone.LoadAsync(session.Token);
            if (!mic.Enabled) throw new VoiceUnavailableException("Authorize microphone access in Settings before starting voice mode.");
            if (mic.Muted) throw new VoiceUnavailableException("The microphone is muted. Unmute it in Settings and start again.");
            if (capture.Status.State is AudioCaptureState.Starting or AudioCaptureState.Capturing or AudioCaptureState.Stopping)
                throw new VoiceUnavailableException("Stop the microphone test first.");
            var initialDevice = await ResolveMicrophoneAsync(mic, session.Token);

            var preferences = await wake.LoadAsync(session.Token);
            var voiceModels = await Task.Run(() => models.Check(session.Token), session.Token);
            if (!voiceModels.WakeReady || !voiceModels.VadReady)
                throw new VoiceUnavailableException("Wake-word or VAD files are unavailable. Use Check local voice models in Microphone Settings.");
            if (!await transcription.CheckAsync(session.Token))
                throw new VoiceUnavailableException("Whisper tiny.en INT8 is unavailable. Use Check local voice models in Microphone Settings.");
            var (verify, speakerError) = await SpeakerVerificationService.LoadPolicyAsync(settings, speaker, session.Token);
            if (speakerError is not null) throw new VoiceUnavailableException(speakerError);

            var output = await outputSettings.LoadAsync(session.Token);
            if (options.SpokenResponses && (!output.Enabled || !await synthesis.CheckAsync(session.Token) ||
                !await playback.CheckAsync(session.Token)))
                throw new VoiceUnavailableException("Enable speech output and check the local voice model and default speakers.");
            try { await validateChat(session.Token); }
            catch (Exception) when (!session.IsCancellationRequested)
            { throw new VoiceUnavailableException("Local Ollama or the selected chat model is unavailable."); }
            await capture.ConfigureAsync(mic, session.Token);

            while (!session.IsCancellationRequested)
            {
                // Capture checks the endpoint it owns throughout recording. While capture is off,
                // recheck the selection before reopening instead of reacting to unrelated MMDevice events.
                var device = await ResolveMicrophoneAsync(mic, session.Token);
                if (device.Id != initialDevice.Id)
                    throw new VoiceUnavailableException("The default microphone changed. Verify the selected device in Settings and start again.");
                using var interaction = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                lock (_gate) _interaction = interaction;
                var current = interaction.Token;
                var id = Guid.NewGuid();
                var phase = VoiceAssistantState.Initializing;
                var transition = new object();
                void Report(VoiceAssistantState state, string message)
                {
                    lock (transition)
                    {
                        if (current.IsCancellationRequested && state != VoiceAssistantState.Cancelling) return;
                        if (!VoiceAssistantTransitions.Allows(phase, state)) return;
                        phase = state;
                        Publish(id, state, message);
                    }
                }
                try
                {
                    lock (_gate) _listeningStarted = true;
                    var sample = await ListenAsync(preferences, verify, sessionId, id, Report, current);
                    current.ThrowIfCancellationRequested();
                    var warning = await RespondAsync(sample, verify, options, output, submit, Report, current);
                    if (warning is not null) _diagnostics.SetError(warning);
                    Report(VoiceAssistantState.Cooldown, warning ?? "Waiting for audio to clear.");
                    // Keep failures visible for a short period before the next listening status.
                    await Task.Delay(warning is null ? options.CooldownMs : Math.Max(options.CooldownMs, 2000), current);
                }
                catch (OperationCanceledException) when (current.IsCancellationRequested)
                {
                    Report(VoiceAssistantState.Cancelling, "Voice interaction cancelled.");
                    if (!session.IsCancellationRequested)
                    {
                        await Task.Delay(options.CooldownMs, session.Token);
                        logger?.LogInformation(183, "Voice session {VoiceSession} recovered after interaction {Interaction} cancelled", sessionId, id);
                    }
                }
                finally { lock (_gate) _interaction = null; }
            }
            session.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            if (token.IsCancellationRequested)
                logger?.LogInformation(184, "Voice session {VoiceSession} observed parent lifetime cancellation", sessionId);
            Publish(Guid.Empty, VoiceAssistantState.Disabled, "Voice listening stopped. Start explicitly to resume.");
        }
        catch (VoiceUnavailableException error)
        {
            Publish(Guid.Empty, VoiceAssistantState.Error, error.Message);
        }
        catch (Exception error)
        {
            logger?.LogWarning(185, "Voice session {VoiceSession} failed with code {FailureCode}", sessionId, error.HResult);
            Publish(Guid.Empty, VoiceAssistantState.Error, "Voice mode stopped. Check microphone, models and local Ollama before restarting.");
        }
        finally
        {
            lock (_gate)
            {
                if (_listeningStarted) _lastCapture = capture.Status;
                _session = null;
            }
        }
    }

    private async Task<AudioDevice> ResolveMicrophoneAsync(MicrophonePreferences preferences, CancellationToken token)
    {
        var inventory = await devices.ListAsync(token);
        token.ThrowIfCancellationRequested();
        var selected = inventory.FirstOrDefault(item => preferences.EndpointId is null
            ? item.IsDefault : item.Id == preferences.EndpointId);
        lock (_gate) _microphoneName = selected?.Name ?? (preferences.EndpointId is null
            ? "Windows default microphone" : "Saved microphone");
        if (!inventory.Any(item => item.Available))
            throw new VoiceUnavailableException("No active capture devices. Connect or enable a microphone in Windows, then start again.");
        return selected is { Available: true } ? selected :
            throw new VoiceUnavailableException(preferences.EndpointId is null
                ? "Windows has no active default recording device. Set one in Windows or explicitly select a microphone in Arvi Settings."
                : "The selected microphone is unavailable. Reconnect it or explicitly select another microphone in Settings.");
    }

    private async Task<SpeechSegment> ListenAsync(VoiceDetectionPreferences preferences, bool verify, Guid sessionId, Guid id,
        Action<VoiceAssistantState, string> report, CancellationToken token)
    {
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(token);
        SpeechSegment? sample = null;
        string? failure = null;
        await detector.RunAsync(preferences with { Enabled = true }, update =>
        {
            if (listening.IsCancellationRequested) return;
            switch (update.State)
            {
                case VoiceDetectionState.WaitingForWakeWord:
                    report(VoiceAssistantState.Waiting, verify ? "Listening for Hey Arvi. Speaker filtering on." :
                        "Listening for Hey Arvi. Nearby speakers can activate voice mode.");
                    break;
                case VoiceDetectionState.WaitingForSpeech:
                case VoiceDetectionState.CollectingSpeech:
                    report(VoiceAssistantState.Listening, update.Message);
                    break;
                case VoiceDetectionState.TimedOut:
                    report(VoiceAssistantState.Waiting, update.Message);
                    break;
                case VoiceDetectionState.Faulted:
                    failure = update.Message;
                    break;
            }
        }, segment =>
        {
            sample = segment;
            logger?.LogInformation(186, "Voice session {VoiceSession} interaction {Interaction} stopping capture for {Origin}",
                sessionId, id, "SpeechHandoff");
            listening.Cancel();
        }, listening.Token, diagnostics: _diagnostics);
        // Detection owns and stops capture before returning. The processing stages never consume microphone frames.
        token.ThrowIfCancellationRequested();
        return sample ?? throw new VoiceUnavailableException(failure ?? "Voice capture ended unexpectedly.");
    }

    private async Task<string?> RespondAsync(SpeechSegment sample, bool verify, VoiceAssistantPreferences options,
        SpeechOutputPreferences output, Func<string, Action<string>, CancellationToken, Task<bool>> submit,
        Action<VoiceAssistantState, string> report, CancellationToken token)
    {
        if (verify)
        {
            report(VoiceAssistantState.Verifying, "Comparing the speaker with the protected profile.");
            var result = await speaker.VerifyAsync(sample, token);
            token.ThrowIfCancellationRequested();
            if (result.Decision != SpeakerDecision.Matched) return $"Speaker check: {result.Decision}. No command sent.";
        }
        report(VoiceAssistantState.Transcribing, "Transcribing speech locally.");
        _diagnostics.RequestStt();
        var command = (await transcription.TranscribeAsync(sample, token)).Text.Trim();
        token.ThrowIfCancellationRequested();
        if (command.Length is 0 or > ChatResponseService.MaxPromptChars) return "No valid transcript to send.";

        report(VoiceAssistantState.Generating, "Waiting for the local response.");
        _diagnostics.SubmitChat();
        if (!options.SpokenResponses)
            return await submit(command, static _ => { }, token) ? null : "Chat is busy or the response could not be completed.";

        using var speaking = CancellationTokenSource.CreateLinkedTokenSource(token);
        var chunks = Channel.CreateBounded<string>(new BoundedChannelOptions(32)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        var offset = 0;
        var transcriptClosed = 0;
        var omitted = false;
        var speechFailed = false;
        var audio = SpeakAsync();
        var chatFinished = false;
        try
        {
            chatFinished = await submit(command, snapshot =>
            {
                if (Volatile.Read(ref transcriptClosed) != 0 || speaking.IsCancellationRequested ||
                    omitted || snapshot.Length <= offset) return;
                if (snapshot.Length > SpeechTextBuffer.InputLimit || !chunks.Writer.TryWrite(snapshot[offset..]))
                {
                    omitted = true;
                    speaking.Cancel();
                    return;
                }
                offset = snapshot.Length;
            }, token);
        }
        finally
        {
            Volatile.Write(ref transcriptClosed, 1);
            chunks.Writer.TryComplete();
            if (!chatFinished) speaking.Cancel();
            await audio;
        }
        token.ThrowIfCancellationRequested();
        if (!chatFinished) return "Chat is busy or the response was interrupted. Playback stopped.";
        if (omitted) return "Speech stopped because the response exceeded its queue. The text response is preserved.";
        return speechFailed ? "Speech output failed. The text response is preserved." : null;

        async Task SpeakAsync()
        {
            try
            {
                await SpeechOutputSession.RunAsync(synthesis, playback, Segments(speaking.Token), output.Speed,
                    output.Volume, _ => report(VoiceAssistantState.Speaking, "Playing speech. Microphone off."), speaking.Token);
            }
            catch (OperationCanceledException) when (speaking.IsCancellationRequested) { }
            catch (Exception)
            {
                speechFailed = true;
                speaking.Cancel();
            }
        }

        async IAsyncEnumerable<string> Segments([EnumeratorCancellation] CancellationToken stop)
        {
            var buffer = new SpeechTextBuffer();
            await foreach (var chunk in chunks.Reader.ReadAllAsync(stop))
                foreach (var segment in buffer.Append(chunk, false, stop))
                {
                    report(VoiceAssistantState.Synthesizing, "Synthesizing speech locally. Microphone off.");
                    yield return segment;
                }
            foreach (var segment in buffer.Append("", true, stop))
            {
                report(VoiceAssistantState.Synthesizing, "Synthesizing speech locally. Microphone off.");
                yield return segment;
            }
        }
    }

    private sealed class VoiceUnavailableException(string message) : Exception(message);
}
