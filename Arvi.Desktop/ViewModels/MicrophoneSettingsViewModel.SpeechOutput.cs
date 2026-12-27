using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Services.Voice;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class MicrophoneSettingsViewModel
{
    private readonly ITextToSpeechService? _synthesis;
    private readonly IAudioPlaybackService? _playback;
    private readonly SpeechOutputPreferenceStore? _speechStore;
    private CancellationTokenSource? _speechStop;
    private Task? _speechWork;
    private bool _speechReady;
    private bool _speechLoaded;

    [ObservableProperty] private bool _speechEnabled;
    [ObservableProperty] private float _speechSpeed = 1;
    [ObservableProperty] private float _speechVolume = .8f;
    [ObservableProperty] private string _speechText = "Hello! I am Arvi, your personal AI assistant. How can I help you today?";
    [ObservableProperty] private string _speechModelStatus = "Voice model has not been checked.";
    [ObservableProperty] private string _speechOutputStatus = "Speech output inactive.";

    public bool CanConfigureSpeech => _speechLoaded && _speechStop is null && _diagnosticCancel is null;

    partial void OnSpeechEnabledChanged(bool value) => UpdateAvailability();
    partial void OnSpeechTextChanged(string value) => TestVoiceCommand.NotifyCanExecuteChanged();

    private async Task LoadSpeechOutputAsync(CancellationToken token)
    {
        if (_speechStore is null || _synthesis is null) return;
        _speechLoaded = false;
        try
        {
            var value = await _speechStore.LoadAsync(token);
            token.ThrowIfCancellationRequested();
            SpeechEnabled = value.Enabled;
            SpeechSpeed = value.Speed;
            SpeechVolume = value.Volume;
            await CheckSpeechModelAsync();
            token.ThrowIfCancellationRequested();
            _speechLoaded = true;
            UpdateAvailability();
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            SpeechOutputStatus = "Speech settings could not be loaded.";
        }
    }

    [RelayCommand]
    private async Task CheckSpeechModelAsync()
    {
        if (_visibility is not { } lifetime || _synthesis is null || _speechStop is not null) return;
        var token = lifetime.Token;
        _speechReady = false;
        SpeechModelStatus = "Checking local voice model.";
        UpdateAvailability();
        try
        {
            var ready = await _synthesis.CheckAsync(token);
            if (token.IsCancellationRequested) return;
            _speechReady = ready;
            SpeechModelStatus = ready ? "Local voice model verified." : "Install Kokoro INT8 under Models/SpeechSynthesis.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) SpeechModelStatus = "Voice model check failed."; }
        finally { if (!token.IsCancellationRequested) UpdateAvailability(); }
    }

    [RelayCommand(CanExecute = nameof(CanConfigureSpeech))]
    private async Task SaveSpeechOutputAsync()
    {
        if (_speechStore is null || _visibility is not { } lifetime || !CanConfigureSpeech) return;
        _productionVoice?.RequestStop();
        var token = lifetime.Token;
        try
        {
            await _speechStore.SaveAsync(new(SpeechEnabled, SpeechSpeed, SpeechVolume), token);
            if (!token.IsCancellationRequested) SpeechOutputStatus = "Speech preferences saved.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) SpeechOutputStatus = "Speech preferences could not be saved."; }
    }

    private bool CanTestVoice() => CanConfigureSpeech && _speechReady && SpeechEnabled && !TestRunning &&
        !VoiceRunning && _productionVoice?.Running != true && _speakerStop is null &&
        !string.IsNullOrWhiteSpace(SpeechText) && _playback is not null;

    [RelayCommand(CanExecute = nameof(CanTestVoice))]
    private async Task TestVoiceAsync()
    {
        if (!CanTestVoice() || _visibility is not { } lifetime) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _speechStop = stop;
        UpdateAvailability();
        try
        {
            _speechWork = SpeakAsync(SpeechText, SpeechSpeed, SpeechVolume, stop.Token);
            await _speechWork;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            SpeechOutputStatus = "Speech stopped.";
        }
        catch (Exception)
        {
            SpeechOutputStatus = "Speech synthesis or playback failed. Check the model and default audio device.";
        }
        finally
        {
            _speechWork = null;
            _speechStop = null;
            UpdateAvailability();
        }
    }

    private async Task SpeakAsync(string text, float speed, float volume, CancellationToken token)
    {
        var buffer = new SpeechTextBuffer();
        SpeechOutputStatus = "Loading voice or synthesizing.";
        var spoken = await SpeechOutputSession.RunAsync(_synthesis!, _playback!, buffer.Append(text, true, token),
            speed, volume, audio => SpeechOutputStatus =
                $"Playing {audio.Duration.TotalSeconds:F2}s. Synthesis took {audio.ProcessingDuration.TotalSeconds:F2}s.", token);
        token.ThrowIfCancellationRequested();
        SpeechOutputStatus = spoken ? "Speech completed." : "Enter speakable text.";
    }

    private bool CanStopSpeechOutput() => _speechStop is not null;

    [RelayCommand(CanExecute = nameof(CanStopSpeechOutput))]
    public async Task StopSpeechOutputAsync()
    {
        if (_speechStop is null) return;
        SpeechOutputStatus = "Stopping speech.";
        _speechStop.Cancel();
        if (_speechWork is { } work)
        {
            try { await work; }
            catch (Exception) { /* The session owner reports the result. */ }
        }
    }
}
