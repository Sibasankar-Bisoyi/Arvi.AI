using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class MicrophoneSettingsViewModel
{
    private readonly IVoiceDetectionModels? _voiceModels;
    private readonly Arvi.AI.Voice.VoiceModelDiagnostics? _modelDiagnostics;
    [ObservableProperty] private IReadOnlyList<string> _modelReadiness = [];

    [RelayCommand]
    private async Task CheckLocalVoiceModelsAsync()
    {
        if (_visibility is not { } lifetime || _modelDiagnostics is null || VoiceDiagnosticsBusy ||
            _productionVoice?.Running == true) return;
        var token = lifetime.Token;
        ModelReadiness = ["Checking local models and Sherpa-ONNX…"];
        try
        {
            var result = await _modelDiagnostics.CheckAsync(token);
            token.ThrowIfCancellationRequested();
            ModelReadiness = result;
            await RefreshVoiceModelsAsync();
            await CheckSpeechModelAsync();
            await RefreshSpeakerAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) ModelReadiness = ["Model diagnostics failed. Check access to the Windows application data directory."]; }
    }
    private readonly VoiceDetectionSession? _voiceSession;
    private readonly VoicePreferenceStore? _voiceStore;
    private readonly ISpeechToTextService? _speechToText;
    [ObservableProperty] private string? _transcriptionStatus;
    [ObservableProperty] private string? _recognizedText;
    private VoiceDetectionPreferences _voicePreferences = new();
    private CancellationTokenSource? _voiceStop;
    private Task? _voiceWork;
    private bool _voiceLoaded;
    private bool _voiceSaving;
    private bool _voiceModelsReady;

    public string WakePhrase => VoiceDetectionPreferences.Phrase;
    public IReadOnlyList<WakeSensitivity> WakeSensitivities { get; } = Enum.GetValues<WakeSensitivity>();
    public bool VoiceRunning => _voiceStop is not null;
    public bool CanEditVoice => _voiceLoaded && !_voiceSaving;
    public bool WakeListeningEnabled
    {
        get => _voicePreferences.Enabled;
        set { if (WakeListeningEnabled != value) _ = SaveVoiceAsync(_voicePreferences with { Enabled = value }); }
    }
    public WakeSensitivity Sensitivity
    {
        get => _voicePreferences.Sensitivity;
        set { if (Sensitivity != value) _ = SaveVoiceAsync(_voicePreferences with { Sensitivity = value }); }
    }

    [ObservableProperty] private string _voiceModelsStatus = "Checking local voice models.";
    [ObservableProperty] private string _voiceStatus = "Voice detection inactive.";
    [ObservableProperty] private string? _lastSpeech;
    [ObservableProperty] private string? _voiceNotice;

    private async Task LoadVoiceAsync(CancellationToken token)
    {
        if (_voiceStore is null || _voiceModels is null) return;
        _voiceLoaded = false;
        _voiceModelsReady = false;
        try
        {
            var preferences = await _voiceStore.LoadAsync(token);
            var result = await Task.Run(() => _voiceModels.Check(token), token);
            if (token.IsCancellationRequested) return;
            _voicePreferences = preferences;
            _voiceLoaded = true;
            ShowModels(result);
            NotifyVoicePreferences();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) VoiceNotice = "Voice detection settings could not be loaded."; }
    }

    [RelayCommand]
    private async Task RefreshVoiceModelsAsync()
    {
        if (_visibility is not { } lifetime || _voiceModels is null) return;
        var token = lifetime.Token;
        try
        {
            var result = await Task.Run(() => _voiceModels.Check(token), token);
            if (!token.IsCancellationRequested) ShowModels(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) VoiceModelsStatus = "Local voice models could not be checked."; }
    }

    private void ShowModels(VoiceModelStatus result)
    {
        _voiceModelsReady = result.WakeReady && result.VadReady;
        VoiceModelsStatus = result.Message;
        UpdateAvailability();
    }

    private async Task SaveVoiceAsync(VoiceDetectionPreferences preferences)
    {
        if (!CanEditVoice || !preferences.IsValid || _voiceStore is null || _visibility is not { } lifetime) return;
        _productionVoice?.RequestStop();
        var token = lifetime.Token;
        _voiceSaving = true;
        NotifyVoicePreferences();
        try
        {
            await StopVoiceAsync();
            await _voiceStore.SaveAsync(preferences, token);
            if (token.IsCancellationRequested) return;
            _voicePreferences = preferences;
            VoiceNotice = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) VoiceNotice = "Voice detection preferences could not be saved."; }
        finally
        {
            _voiceSaving = false;
            NotifyVoicePreferences();
        }
    }

    private void NotifyVoicePreferences()
    {
        OnPropertyChanged(nameof(WakeListeningEnabled));
        OnPropertyChanged(nameof(Sensitivity));
        UpdateAvailability();
    }

    private bool CanStartVoice() => _voiceSession is not null && CanEditVoice && WakeListeningEnabled &&
        _voiceModelsReady && !VoiceRunning && !TestRunning && CanTest();

    [RelayCommand(CanExecute = nameof(CanStartVoice))]
    private Task StartVoiceAsync() => RunVoiceAsync(null);

    [RelayCommand(CanExecute = nameof(CanStartVoice))]
    private Task TestSpeechRecognitionAsync() => RunVoiceAsync(_speechToText);

    private async Task RunVoiceAsync(ISpeechToTextService? recognizer)
    {
        if (!CanStartVoice() || _voiceSession is null || _visibility is not { } lifetime) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        _voiceStop = stop;
        LastSpeech = null;
        RecognizedText = null;
        TranscriptionStatus = null;
        VoiceStatus = "Starting voice detection.";
        UpdateAvailability();
        try
        {
            _meter.Start();
            _voiceWork = RunAsync();
            await _voiceWork;
            async Task RunAsync()
            {
                using var capture = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                SpeechSegment? segment = null;
                if (recognizer is not null)
                {
                    TranscriptionStatus = "Checking the local English model.";
                    if (!await recognizer.CheckAsync(stop.Token))
                    {
                        TranscriptionStatus = "Install verified tiny.en files under Models/SpeechRecognition.";
                        return;
                    }
                    TranscriptionStatus = "Model ready. Say Hey Arvi, then speak a command.";
                }
                stop.Token.ThrowIfCancellationRequested();
                await _voiceSession.RunAsync(_voicePreferences, update =>
            {
                if (_dispatcher.HasShutdownStarted) return;
                _ = _dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(stop, _voiceStop) || _visibility is null || stop.IsCancellationRequested ||
                        (segment is not null && update.State == VoiceDetectionState.Cancelled)) return;
                    VoiceStatus = update.Message;
                    if (update.SpeechDuration is { } duration)
                        LastSpeech = $"Last speech segment: {duration.TotalSeconds:F2} seconds";
                });
                }, recognizer is null ? null : completed =>
                {
                    segment = completed;
                    capture.Cancel();
                }, capture.Token);
                if (recognizer is null || segment is null) return;
                stop.Token.ThrowIfCancellationRequested();
                TranscriptionStatus = "Loading model or transcribing locally.";
                var result = await recognizer.TranscribeAsync(segment, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if (_visibility is null || !ReferenceEquals(stop, _voiceStop)) return;
                RecognizedText = result.Text;
                var outcome = result.Text.Length == 0 ? "No speech recognized." : "Transcription complete.";
                TranscriptionStatus = $"{outcome} Audio {result.AudioDuration.TotalSeconds:F2}s. Processing {result.ProcessingDuration.TotalSeconds:F2}s.";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) { if (!stop.IsCancellationRequested) TranscriptionStatus = "Local speech recognition failed."; }
        finally
        {
            _voiceWork = null;
            _voiceStop = null;
            if (stop.IsCancellationRequested && _visibility is not null)
            {
                VoiceStatus = "Voice detection stopped.";
                if (recognizer is not null) TranscriptionStatus = "Speech recognition cancelled.";
            }
            UpdateCaptureStatus();
        }
    }

    private bool CanStopVoice() => VoiceRunning;

    [RelayCommand(CanExecute = nameof(CanStopVoice))]
    public async Task StopVoiceAsync()
    {
        _voiceStop?.Cancel();
        if (_voiceWork is { } work)
        {
            try { await work; }
            catch (Exception) { /* The session owner reports the outcome. */ }
        }
    }
}
