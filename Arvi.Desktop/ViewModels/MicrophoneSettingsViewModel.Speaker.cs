using System.Windows;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class MicrophoneSettingsViewModel
{
    private const string SpeakerEnabledKey = SpeakerVerificationService.EnabledSettingKey;
    private readonly ISpeakerVerificationService? _speaker;
    private readonly IUserSettingsRepository? _speakerSettings;
    private CancellationTokenSource? _speakerStop;
    private Task? _speakerWork;
    private bool _speakerReady;
    private bool _speakerSaving;

    [ObservableProperty] private bool _speakerEnabled;
    [ObservableProperty] private string _speakerModelStatus = "Speaker model has not been checked.";
    [ObservableProperty] private string _speakerProfileStatus = "Voice profile has not been checked.";
    [ObservableProperty] private string _speakerStatus = "Speaker verification inactive.";

    partial void OnSpeakerEnabledChanged(bool value)
    {
        if (!value) _speakerStop?.Cancel();
        UpdateAvailability();
    }

    private async Task LoadSpeakerAsync(CancellationToken token)
    {
        if (_speaker is null || _speakerSettings is null) return;
        try
        {
            var enabled = await _speakerSettings.GetAsync(SpeakerEnabledKey, token);
            token.ThrowIfCancellationRequested();
            SpeakerEnabled = enabled == "true";
            await RefreshSpeakerAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) SpeakerStatus = "Speaker preferences are unavailable."; }
    }

    [RelayCommand]
    private async Task RefreshSpeakerAsync()
    {
        if (_speaker is null || _visibility is not { } lifetime || _speakerStop is not null) return;
        var token = lifetime.Token;
        _speakerReady = false;
        UpdateAvailability();
        try
        {
            var ready = await _speaker.CheckModelAsync(token);
            token.ThrowIfCancellationRequested();
            _speakerReady = ready;
            SpeakerModelStatus = ready ? "Local CAM++ model verified." : "Install the verified CAM++ model under Models/SpeakerVerification.";
            var hasProfile = await _speaker.HasProfileAsync(token);
            token.ThrowIfCancellationRequested();
            SpeakerProfileStatus = hasProfile ? "Protected profile available." : "No compatible voice profile.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) SpeakerProfileStatus = "Voice profile unavailable or damaged."; }
        finally { UpdateAvailability(); }
    }

    [RelayCommand]
    private async Task SaveSpeakerPreferenceAsync()
    {
        if (_speakerSettings is null || _visibility is not { } lifetime || _speakerSaving || _speakerStop is not null ||
            _diagnosticCancel is not null) return;
        _productionVoice?.RequestStop();
        var token = lifetime.Token;
        _speakerSaving = true;
        UpdateAvailability();
        try
        {
            await StopVoiceAsync();
            await _speakerSettings.UpsertAsync(new Dictionary<string, string>
            {
                [SpeakerEnabledKey] = SpeakerEnabled ? "true" : "false"
            }, token);
            if (!token.IsCancellationRequested) SpeakerStatus = "Speaker preference saved.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) SpeakerStatus = "Speaker preference could not be saved."; }
        finally { _speakerSaving = false; UpdateAvailability(); }
    }

    private bool CanCaptureSpeaker() => _speaker is not null && _speakerReady && SpeakerEnabled &&
        _voiceSession is not null && CanEditVoice && _voiceModelsReady && !TestRunning && CanTest();

    [RelayCommand(CanExecute = nameof(CanCaptureSpeaker))]
    private Task EnrollSpeakerAsync() => RunSpeakerAsync(enroll: true);

    [RelayCommand(CanExecute = nameof(CanCaptureSpeaker))]
    private Task TestSpeakerAsync() => RunSpeakerAsync(enroll: false);

    private async Task RunSpeakerAsync(bool enroll)
    {
        if (!CanCaptureSpeaker() || _speaker is null || _visibility is not { } lifetime) return;
        if (enroll && MessageBox.Show("Enroll your own voice with five samples? A protected biometric template will be saved for this Windows account and will replace any existing profile after successful enrollment.",
            "Authorize voice enrollment or replacement", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _speakerStop = stop;
        UpdateAvailability();
        try
        {
            _speakerWork = RunAsync();
            await _speakerWork;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { SpeakerStatus = "Speaker test cancelled."; }
        catch (TimeoutException) { SpeakerStatus = "No complete speech sample was received. Try again."; }
        catch (Exception) { SpeakerStatus = "Speaker operation failed. Check the microphone, model and sample consistency."; }
        finally
        {
            _speakerWork = null;
            _speakerStop = null;
            UpdateCaptureStatus();
        }

        async Task RunAsync()
        {
            if (enroll)
            {
                await _speaker.EnrollAsync((index, token) =>
                    _dispatcher.InvokeAsync(() => CaptureSpeakerSampleAsync(index, token)).Task.Unwrap(), true, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                SpeakerProfileStatus = "Protected profile available.";
                SpeakerStatus = "Enrollment completed.";
                return;
            }
            var sample = await CaptureSpeakerSampleAsync(null, stop.Token);
            SpeakerStatus = "Comparing local speaker embeddings.";
            var result = await _speaker.VerifyAsync(sample, stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            SpeakerStatus = result.Similarity is { } similarity
                ? $"{result.Decision}. Cosine similarity {similarity:F3}, test threshold {result.Threshold:F2}. {result.ProcessingTime.TotalMilliseconds:F0} ms."
                : $"{result.Decision}. No speaker match established.";
        }
    }

    private async Task<SpeechSegment> CaptureSpeakerSampleAsync(int? index, CancellationToken token)
    {
        var attempts = index.HasValue ? 3 : 1;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var prefix = index.HasValue ? $"Sample {index}/5, attempt {attempt}/{attempts}. " : "";
            SpeakerStatus = prefix + "Say Hey Arvi, then speak naturally for 3–5 seconds.";
            using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
            capture.CancelAfter(TimeSpan.FromSeconds(30));
            SpeechSegment? sample = null;
            string? captureFailure = null;
            await _voiceSession!.RunAsync(_voicePreferences with { Enabled = true }, update =>
            {
                if (update.State == VoiceDetectionState.Faulted) captureFailure = update.Message;
                if (update.State != VoiceDetectionState.CollectingSpeech) return;
                _ = _dispatcher.InvokeAsync(() =>
                {
                    if (!capture.IsCancellationRequested) SpeakerStatus = prefix + "Speech detected. Keep speaking, then pause.";
                });
            }, completed =>
            {
                sample = completed;
                capture.Cancel();
            }, capture.Token);
            token.ThrowIfCancellationRequested();
            if (captureFailure is not null) throw new InvalidOperationException(captureFailure);
            if (sample is null) continue;
            if (index is null || SpeakerVerificationService.IsUsable(sample, 96000, 160000))
            {
                SpeakerStatus = prefix + "Validating sample.";
                return sample;
            }
            SpeakerStatus = prefix + "Sample rejected for duration or level. Prepare to retry.";
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
        throw new TimeoutException("No eligible speech sample was captured.");
    }

    private bool CanStopSpeaker() => _speakerStop is not null;

    [RelayCommand(CanExecute = nameof(CanStopSpeaker))]
    public async Task StopSpeakerAsync()
    {
        _speakerStop?.Cancel();
        if (_speakerWork is { } work)
        {
            try { await work; }
            catch (Exception) { /* The session owner reports the result. */ }
        }
    }

    [RelayCommand]
    private async Task DeleteSpeakerProfileAsync()
    {
        if (_speaker is null || _speakerStop is not null || _visibility is not { } lifetime) return;
        if (MessageBox.Show("Delete the local protected voice profile?", "Delete voice profile",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _productionVoice?.RequestStop();
        var token = lifetime.Token;
        try
        {
            await _speaker.DeleteAsync(token);
            if (!token.IsCancellationRequested) SpeakerProfileStatus = "Voice profile deleted.";
        }
        catch (Exception) { if (!token.IsCancellationRequested) SpeakerProfileStatus = "Voice profile could not be deleted."; }
    }
}
