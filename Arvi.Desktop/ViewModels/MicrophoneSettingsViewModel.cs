using System.Windows.Threading;
using Arvi.Application.Abstractions.Audio;
using Arvi.Application.Interfaces;
using Arvi.Application.Models.Settings;
using Arvi.Application.Services;
using Arvi.Application.Services.Voice;
using Arvi.Domain.Audio;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class MicrophoneSettingsViewModel : BaseViewModel
{
    private readonly IAudioDeviceService _devices;
    private readonly IMicrophoneCaptureService _capture;
    private readonly MicrophonePreferenceStore _store;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _meter = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private CancellationTokenSource? _visibility;
    private MicrophonePreferences _preferences = new();
    private bool _updating;
    private bool _saving;
    private bool _loaded;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _canPersist;
    private readonly VoiceAssistantService? _productionVoice;

    internal bool VoiceDiagnosticsBusy => _diagnosticCancel is not null || _saving || _voiceSaving || _speakerSaving || VoiceRunning || TestRunning ||
        _speechStop is not null || _speakerStop is not null;
    internal void RefreshVoiceOwnership() => UpdateAvailability();

    public sealed record DeviceOption(string? Id, string Name, bool Available);

    [ObservableProperty] private IReadOnlyList<DeviceOption> _deviceChoices = [];
    [ObservableProperty] private DeviceOption? _selectedDevice;
    [ObservableProperty] private double _inputLevel;
    [ObservableProperty] private string _captureStatus = "Microphone access is off.";
    [ObservableProperty] private string? _notice;
    [ObservableProperty] private long _droppedFrames;
    [ObservableProperty] private int _bufferedFrames;
    [ObservableProperty] private string? _voiceDiagnosticsText;

    public MicrophoneSettingsViewModel(IAudioDeviceService devices, IMicrophoneCaptureService capture, MicrophonePreferenceStore store,
        IVoiceDetectionModels? voiceModels = null, VoiceDetectionSession? voiceSession = null,
        VoicePreferenceStore? voiceStore = null, ISpeechToTextService? speechToText = null,
        ITextToSpeechService? synthesis = null, IAudioPlaybackService? playback = null, SpeechOutputPreferenceStore? speechStore = null,
        ISpeakerVerificationService? speaker = null, IUserSettingsRepository? speakerSettings = null,
        VoiceAssistantService? productionVoice = null, Arvi.AI.Voice.VoiceModelDiagnostics? modelDiagnostics = null)
    {
        _devices = devices;
        _capture = capture;
        _store = store;
        _voiceModels = voiceModels;
        _voiceSession = voiceSession;
        _voiceStore = voiceStore;
        _speechToText = speechToText;
        _synthesis = synthesis;
        _playback = playback;
        _speechStore = speechStore;
        _speaker = speaker;
        _speakerSettings = speakerSettings;
        _productionVoice = productionVoice;
        _modelDiagnostics = modelDiagnostics;
        _meter.Tick += (_, _) => UpdateCaptureStatus();
    }

    public bool AccessEnabled
    {
        get => _preferences.Enabled;
        set { if (value != AccessEnabled) _ = ApplyAsync(_preferences with { Enabled = value }); }
    }

    public bool Muted
    {
        get => _preferences.Muted;
        set { if (value != Muted) _ = ApplyAsync(_preferences with { Muted = value }); }
    }

    public bool CanEdit => _loaded && !_saving;
    public bool TestRunning => _capture.Status.State is AudioCaptureState.Starting or AudioCaptureState.Capturing or AudioCaptureState.Stopping;
    public string TestLabel => TestRunning ? "Stop microphone test" : "Test microphone";

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        if (!_updating && value is not null && value.Id != _preferences.EndpointId)
            _ = ApplyAsync(_preferences with { EndpointId = value.Id });
        UpdateAvailability();
    }

    public async void Activate()
    {
        if (_visibility is not null) return;
        var lifetime = new CancellationTokenSource();
        _visibility = lifetime;
        var token = lifetime.Token;
        _loaded = false;
        _canPersist = false;
        Notice = null;
        _devices.DevicesChanged += DevicesChanged;
        try
        {
            var preferences = await _store.LoadAsync(token);
            if (token.IsCancellationRequested) return;
            _preferences = preferences;
            if (_productionVoice?.Running != true) await _capture.ConfigureAsync(preferences, token);
            if (token.IsCancellationRequested) return;
            _canPersist = true;
            _loaded = true;
            NotifyPreferences();
            await RefreshDevicesAsync();
            await LoadVoiceAsync(token);
            await LoadSpeechOutputAsync(token);
            await LoadSpeakerAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) Notice = "Microphone preferences could not be loaded."; }
        finally
        {
            if (!token.IsCancellationRequested) UpdateCaptureStatus();
        }
    }

    public async Task DeactivateAsync()
    {
        if (_visibility is not { } lifetime) return;
        _visibility = null;
        _loaded = false;
        _devices.DevicesChanged -= DevicesChanged;
        lifetime.Cancel();
        lifetime.Dispose();
        _meter.Stop();
        await ClearAudioDiagnosticsAsync();
        await StopVoiceAsync();
        RecognizedText = null;
        await StopSpeechOutputAsync();
        await StopSpeakerAsync();
        if (_productionVoice?.Running != true) await _capture.StopAsync();
        UpdateCaptureStatus();
    }

    private async Task ApplyAsync(MicrophonePreferences value)
    {
        if (!CanEdit || _visibility is not { } lifetime) return;
        _productionVoice?.RequestStop();
        var token = lifetime.Token;
        _saving = true;
        _canPersist = false;
        _preferences = value;
        NotifyPreferences();
        try
        {
            await ClearAudioDiagnosticsAsync();
            await StopVoiceAsync();
            await StopSpeakerAsync();
            await _capture.ConfigureAsync(value, token);
            await _store.SaveAsync(value, token);
            if (!token.IsCancellationRequested)
            {
                _canPersist = true;
                Notice = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) Notice = "Microphone preferences could not be saved."; }
        finally
        {
            _saving = false;
            UpdateCaptureStatus();
        }
    }

    private void NotifyPreferences()
    {
        OnPropertyChanged(nameof(AccessEnabled));
        OnPropertyChanged(nameof(Muted));
        UpdateAvailability();
    }

    private void DevicesChanged(object? sender, EventArgs args)
    {
        if (!_dispatcher.HasShutdownStarted)
            _ = _dispatcher.InvokeAsync(() =>
            {
                if (_visibility is null) return;
                _speakerStop?.Cancel();
                _ = RefreshDevicesAsync();
            });
    }

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        if (_visibility is not { } lifetime) return;
        if (_refreshing) { _refreshPending = true; return; }
        _refreshing = true;
        var token = lifetime.Token;
        try
        {
            var devices = await _devices.ListAsync(token);
            if (token.IsCancellationRequested) return;
            var defaultDevice = devices.FirstOrDefault(device => device.IsDefault && device.Available);
            var choices = new List<DeviceOption>
            {
                new(null, defaultDevice is null ? "Default system microphone (unavailable)" : $"Default system microphone ({defaultDevice.Name})",
                    defaultDevice is not null)
            };
            choices.AddRange(devices.OrderBy(device => device.Name)
                .Select(device => new DeviceOption(device.Id, device.Available ? device.Name : device.Name + " (unavailable)", device.Available)));
            if (choices.All(choice => choice.Id != _preferences.EndpointId))
                choices.Add(new(_preferences.EndpointId, "Saved microphone (disconnected)", false));
            _updating = true;
            try
            {
                DeviceChoices = choices;
                SelectedDevice = choices.Single(choice => choice.Id == _preferences.EndpointId);
            }
            finally { _updating = false; }
            if (Notice == "Microphone devices could not be listed.") Notice = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                DeviceChoices = [];
                SelectedDevice = null;
                Notice = "Microphone devices could not be listed.";
            }
        }
        finally
        {
            _refreshing = false;
            UpdateCaptureStatus();
            if (_refreshPending)
            {
                _refreshPending = false;
                _ = RefreshDevicesAsync();
            }
        }
    }

    private bool CanTest() => _diagnosticCancel is null && _productionVoice?.Running != true && _speakerStop is null && _speechStop is null && !VoiceRunning &&
        (TestRunning || (CanEdit && _canPersist && AccessEnabled && !Muted && SelectedDevice is { Available: true }));

    [RelayCommand(CanExecute = nameof(CanTest), AllowConcurrentExecutions = true)]
    private async Task ToggleTestAsync()
    {
        if (_visibility is not { } lifetime || !CanTest()) return;
        var token = lifetime.Token;
        try
        {
            if (TestRunning) await _capture.StopAsync();
            else
            {
                _voiceDiagnostics = null;
                _meter.Start();
                await _capture.StartAsync(token);
                if (!token.IsCancellationRequested && _capture.Status.State == AudioCaptureState.Capturing)
                    _ = DrainTestAudioAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { UpdateCaptureStatus(); }
    }

    private async Task DrainTestAudioAsync(CancellationToken token)
    {
        try
        {
            await foreach (var _ in _capture.ReadFramesAsync(token).ConfigureAwait(false)) { }
        }
        catch (Exception)
        {
            if (_dispatcher.HasShutdownStarted) return;
            await _dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested)
                    Notice = "Microphone input could not be read. Stop the test and check the selected device.";
            });
        }
    }

    private void UpdateCaptureStatus()
    {
        var status = _capture.Status;
        VoiceDiagnosticsText = VoiceDiagnosticsDisplay.Format(status, _voiceDiagnostics?.Snapshot, SelectedDevice?.Name);
        InputLevel = status.Peak;
        DroppedFrames = status.DroppedFrames;
        BufferedFrames = status.BufferedFrames;
        CaptureStatus = status.Error ?? status.State switch
        {
            AudioCaptureState.Disabled => "Microphone access is off.",
            AudioCaptureState.Muted => "Microphone muted.",
            AudioCaptureState.Starting => "Starting microphone…",
            AudioCaptureState.Capturing => "Microphone active.",
            AudioCaptureState.Stopping => "Stopping microphone…",
            _ when SelectedDevice is not { Available: true } => "The selected microphone is unavailable.",
            _ => "Microphone inactive."
        };
        if (!TestRunning && !VoiceRunning) _meter.Stop();
        UpdateAvailability();
    }

    private void UpdateAvailability()
    {
        UpdateRecordingAvailability();
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(TestRunning));
        OnPropertyChanged(nameof(TestLabel));
        ToggleTestCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEditVoice));
        OnPropertyChanged(nameof(VoiceRunning));
        StartVoiceCommand.NotifyCanExecuteChanged();
        TestSpeechRecognitionCommand.NotifyCanExecuteChanged();
        TestSpeechRecognitionDirectlyCommand.NotifyCanExecuteChanged();
        StopVoiceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanConfigureSpeech));
        TestVoiceCommand.NotifyCanExecuteChanged();
        StopSpeechOutputCommand.NotifyCanExecuteChanged();
        SaveSpeechOutputCommand.NotifyCanExecuteChanged();
        EnrollSpeakerCommand.NotifyCanExecuteChanged();
        TestSpeakerCommand.NotifyCanExecuteChanged();
        StopSpeakerCommand.NotifyCanExecuteChanged();
    }
}
