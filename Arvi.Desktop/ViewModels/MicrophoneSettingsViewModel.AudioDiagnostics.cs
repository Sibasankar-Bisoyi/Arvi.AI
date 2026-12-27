using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class MicrophoneSettingsViewModel
{
    private AudioDiagnosticRecording? _diagnosticRecording;
    private CancellationTokenSource? _diagnosticCancel, _recordFinish;
    private Task? _diagnosticWork;

    [ObservableProperty] private string _recordingStatus = "No recording.";
    [ObservableProperty] private string? _recordingMetrics;
    [ObservableProperty] private string? _recordingResult;

    private bool CanStartRecording() => _capture is IAudioDiagnosticCapture && !TestRunning &&
        !VoiceDiagnosticsBusy && CanTest();
    private bool CanStopRecording() => _recordFinish is { IsCancellationRequested: false };
    private bool CanCancelDiagnostic() => _recordFinish is null && _diagnosticCancel is { IsCancellationRequested: false };
    private bool CanUseRecording() => _diagnosticRecording is not null && !VoiceDiagnosticsBusy && CanTest();
    private bool CanDeleteRecording() => _diagnosticRecording is not null && _diagnosticCancel is null;

    [RelayCommand(CanExecute = nameof(CanStartRecording))]
    private Task StartRecordingAsync()
    {
        if (!CanStartRecording()) return Task.CompletedTask;
        DeleteRecording();
        return RunDiagnosticAsync("Recording microphone audio · 30 seconds maximum", async token =>
        {
            using var finish = new CancellationTokenSource();
            _recordFinish = finish;
            UpdateAvailability();
            try
            {
                _diagnosticRecording = await ((IAudioDiagnosticCapture)_capture).RecordAsync(finish.Token, token);
            }
            finally
            {
                _recordFinish = null;
                UpdateAvailability();
            }
            var recording = _diagnosticRecording;
            RecordingMetrics = await Task.Run(() => AudioDiagnosticReplay.Describe(recording, token), token);
        }, "Recording stopped. Audio is held in memory.");
    }

    [RelayCommand(CanExecute = nameof(CanStopRecording))]
    private void StopRecording()
    {
        _recordFinish?.Cancel();
        RecordingStatus = "Stopping recording…";
        UpdateAvailability();
    }

    [RelayCommand(CanExecute = nameof(CanCancelDiagnostic))]
    private void CancelDiagnostic() => _diagnosticCancel?.Cancel();

    [RelayCommand(CanExecute = nameof(CanUseRecording))]
    private Task PlayOriginalAudioAsync() => PlayRecordingAsync(original: true);

    [RelayCommand(CanExecute = nameof(CanUseRecording))]
    private Task PlayNormalizedAudioAsync() => PlayRecordingAsync(original: false);

    private Task PlayRecordingAsync(bool original)
    {
        if (!CanUseRecording() || _diagnosticRecording is not { } recording) return Task.CompletedTask;
        return RunDiagnosticAsync(original ? "Playing original audio…" : "Playing normalized audio…", token =>
        {
            if (_playback is not IAudioDiagnosticPlayback player)
                throw new InvalidOperationException("Recording playback is unavailable.");
            return player.PlayRecordingAsync(original ? recording.Original : recording.Normalized,
                original ? recording.OriginalFormat : AudioFormat.Speech, token);
        }, "Playback completed.");
    }

    [RelayCommand(CanExecute = nameof(CanUseRecording))]
    private Task TestRecordedWakeAsync()
    {
        if (!CanUseRecording() || _diagnosticRecording is not { } recording) return Task.CompletedTask;
        var sensitivity = _voicePreferences.Sensitivity;
        return RunDiagnosticAsync("Testing wake-word detection…", async token =>
        {
            var models = _voiceModels ?? throw new InvalidOperationException("Wake models are unavailable.");
            RecordingResult = await Task.Run(() => AudioDiagnosticReplay.Wake(recording, models, sensitivity, token), token);
        }, "Wake-word test completed.");
    }

    [RelayCommand(CanExecute = nameof(CanUseRecording))]
    private Task TestRecordedVadAsync() => TestRecordedSpeechAsync(transcribe: false);

    [RelayCommand(CanExecute = nameof(CanUseRecording))]
    private Task TestRecordedSttAsync() => TestRecordedSpeechAsync(transcribe: true);

    private Task TestRecordedSpeechAsync(bool transcribe)
    {
        if (!CanUseRecording() || _diagnosticRecording is not { } recording) return Task.CompletedTask;
        var preferences = _voicePreferences;
        return RunDiagnosticAsync(transcribe ? "Testing speech recognition…" : "Testing VAD…", async token =>
        {
            if (!transcribe)
            {
                var models = _voiceModels ?? throw new InvalidOperationException("Local VAD is unavailable.");
                RecordingResult = await Task.Run(() => AudioDiagnosticReplay.Vad(recording, models, preferences, token), token);
                return;
            }
            ISpeakerVerificationService? verifier = null;
            if (_speakerSettings is null || _speaker is null || _speechToText is null)
                throw new InvalidOperationException("Local speech recognition or speaker settings are unavailable.");
            var policy = await SpeakerVerificationService.LoadPolicyAsync(_speakerSettings, _speaker, token);
            if (policy.Error is { } error) throw new InvalidOperationException(error);
            if (policy.Verify) verifier = _speaker;
            if (!await _speechToText.CheckAsync(token))
                throw new InvalidOperationException("Check the local Whisper model files.");
            RecordingResult = await Task.Run(() =>
                AudioDiagnosticReplay.TranscribeAsync(recording, _speechToText, verifier, token), token);
        }, transcribe ? "Speech recognition test completed." : "VAD test completed.");
    }

    private async Task RunDiagnosticAsync(string status, Func<CancellationToken, Task> action, string completed)
    {
        if (_visibility is not { } lifetime) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _diagnosticCancel = cancel;
        RecordingStatus = status;
        RecordingResult = null;
        UpdateAvailability();
        try
        {
            _diagnosticWork = action(cancel.Token);
            await _diagnosticWork;
            cancel.Token.ThrowIfCancellationRequested();
            RecordingStatus = completed;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { RecordingStatus = "Audio diagnostic cancelled."; }
        catch (InvalidOperationException error) { RecordingStatus = error.Message; }
        catch (Exception) { RecordingStatus = "Audio diagnostic failed. Check the selected Windows device and local model files."; }
        finally
        {
            _diagnosticWork = null;
            _diagnosticCancel = null;
            UpdateAvailability();
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteRecording))]
    private void DeleteRecording()
    {
        _diagnosticRecording?.Dispose();
        _diagnosticRecording = null;
        RecordingMetrics = RecordingResult = null;
        RecordingStatus = "No recording.";
        UpdateAvailability();
    }

    internal async Task ClearAudioDiagnosticsAsync()
    {
        _diagnosticCancel?.Cancel();
        if (_diagnosticWork is { } work)
        {
            try { await work; }
            catch (Exception) { /* The command publishes the outcome. */ }
        }
        DeleteRecording();
    }

    private void UpdateRecordingAvailability()
    {
        StartRecordingCommand.NotifyCanExecuteChanged();
        StopRecordingCommand.NotifyCanExecuteChanged();
        CancelDiagnosticCommand.NotifyCanExecuteChanged();
        PlayOriginalAudioCommand.NotifyCanExecuteChanged();
        PlayNormalizedAudioCommand.NotifyCanExecuteChanged();
        TestRecordedWakeCommand.NotifyCanExecuteChanged();
        TestRecordedVadCommand.NotifyCanExecuteChanged();
        TestRecordedSttCommand.NotifyCanExecuteChanged();
        DeleteRecordingCommand.NotifyCanExecuteChanged();
    }
}
