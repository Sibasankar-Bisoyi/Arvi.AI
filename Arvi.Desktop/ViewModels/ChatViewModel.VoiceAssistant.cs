using Arvi.Application.Interfaces;
using Arvi.Application.Services.Voice;
using Arvi.Desktop.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed partial class ChatViewModel
{
    private readonly VoiceAssistantService? _voiceAssistant;
    private readonly VoiceAssistantPreferenceStore? _voicePreferences;
    private readonly MicrophoneSettingsViewModel? _microphoneSettings;
    private VoiceAssistantState _voiceState = VoiceAssistantState.Disabled;
    private bool _voiceSubmitting;
    private bool _voiceLoaded;
    private bool _voiceBusy;
    private long _voiceRevision;
    private long _voiceSequence;
    private Task? _voiceWork;
    private int _voiceCooldown = 1000;

    [ObservableProperty] private bool _voiceModeEnabled;
    [ObservableProperty] private bool _voiceSpokenResponses;
    [ObservableProperty] private string _voiceAssistantStatus = "Voice off. Start listening explicitly to use Hey Arvi.";
    [ObservableProperty] private string? _voiceDiagnosticsText;
    [ObservableProperty] private double _voiceInputLevel;

    internal void RefreshVoiceDiagnostics()
    {
        if (_voiceAssistant is null || _disposed) return;
        var (microphone, capture, pipeline) = _voiceAssistant.Diagnostics;
        VoiceInputLevel = capture.Peak;
        VoiceDiagnosticsText = VoiceDiagnosticsDisplay.Format(capture, pipeline, microphone, _voiceState.ToString());
    }
    partial void OnVoiceModeEnabledChanged(bool value)
    {
        if (!value) _voiceAssistant?.RequestStop();
        StartVoiceAssistantCommand.NotifyCanExecuteChanged();
    }

    partial void OnVoiceSpokenResponsesChanged(bool value) => _voiceAssistant?.RequestStop();

    [RelayCommand]
    private async Task LoadVoiceAssistantAsync()
    {
        if (_voiceLoaded || _voicePreferences is null || _disposed) return;
        try
        {
            var saved = await _voicePreferences.LoadAsync(_lifetime.Token);
            if (_disposed) return;
            VoiceModeEnabled = saved.Enabled;
            VoiceSpokenResponses = saved.SpokenResponses;
            _voiceCooldown = saved.CooldownMs;
            _voiceLoaded = true;
            StartVoiceAssistantCommand.NotifyCanExecuteChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_disposed) VoiceAssistantStatus = "Voice preferences are unavailable."; }
    }

    private bool CanStartVoiceAssistant() => _voiceLoaded && VoiceModeEnabled && !_voiceBusy && !_disposed;
    private bool CanStopVoiceAssistant() => _voiceBusy;

    [RelayCommand(CanExecute = nameof(CanStartVoiceAssistant))]
    private async Task StartVoiceAssistantAsync()
    {
        if (!CanStartVoiceAssistant() || _voiceAssistant is null) return;
        if (_microphoneSettings?.VoiceDiagnosticsBusy == true)
        {
            VoiceAssistantStatus = "Stop the audio diagnostic test before starting voice mode.";
            return;
        }
        _voiceBusy = true;
        _voiceSequence = 0;
        var revision = ++_voiceRevision;
        NotifyVoiceCommands();
        try
        {
            _voiceWork = _voiceAssistant.RunAsync(new(VoiceModeEnabled, VoiceSpokenResponses, _voiceCooldown),
                ValidateVoiceChatAsync, SubmitVoiceChatAsync, update =>
                {
                    if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
                    {
                        if (!dispatcher.HasShutdownStarted) _ = dispatcher.InvokeAsync(() => ShowVoice(update, revision));
                    }
                    else ShowVoice(update, revision);
                }, _lifetime.Token);
            _microphoneSettings?.RefreshVoiceOwnership();
            await _voiceWork;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_disposed) VoiceAssistantStatus = "Voice mode could not start."; }
        finally
        {
            ++_voiceRevision;
            _voiceBusy = false;
            _voiceWork = null;
            if (!_disposed)
            {
                NotifyVoiceCommands();
                UpdateOrbState();
            }
            _microphoneSettings?.RefreshVoiceOwnership();
        }
    }

    private async Task ValidateVoiceChatAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_persistence is null || _runtime is null || !SelectedModelAvailable || !_preferencesReady ||
            _responses is not IStreamingChatResponseService streaming || _selectedModel is null)
            throw new InvalidOperationException("Chat is not ready.");
        await streaming.ValidateAsync(_selectedModel, token);
    }

    private async Task<bool> SubmitVoiceChatAsync(string text, Action<string> progress, CancellationToken token)
    {
        if (_disposed || _localBusy || _modelBusy || !CanNavigateConversations || IsGenerating ||
            _persistence is null || !SelectedModelAvailable || !_preferencesReady || _selectedModel is null ||
            _responses is not IStreamingChatResponseService streaming)
            return false;
        token.ThrowIfCancellationRequested();
        var success = false;
        _localBusy = _voiceSubmitting = true;
        _modelOperationStatus = null;
        UpdateRuntimeState();
        try
        {
            await SendToConversationAsync(text, streaming, _selectedModel, progress, completed => success = completed, token);
            return success;
        }
        finally
        {
            _localBusy = _voiceSubmitting = false;
            _activeConversation = null;
            UpdateRuntimeState();
            UpdateGenerationState();
        }
    }

    [RelayCommand]
    private async Task SaveVoiceAssistantAsync()
    {
        if (!_voiceLoaded || _voicePreferences is null || _disposed) return;
        try
        {
            await _voicePreferences.SaveAsync(new(VoiceModeEnabled, VoiceSpokenResponses, _voiceCooldown), _lifetime.Token);
            if (!_voiceBusy && !_disposed) VoiceAssistantStatus = "Voice preferences saved. Start listening explicitly.";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_disposed) VoiceAssistantStatus = "Voice preferences could not be saved."; }
    }

    [RelayCommand(CanExecute = nameof(CanStopVoiceAssistant))]
    public async Task StopVoiceAssistantAsync()
    {
        _voiceAssistant?.RequestStop();
        if (_voiceWork is { } work) await work;
    }

    [RelayCommand(CanExecute = nameof(CanStopVoiceAssistant))]
    private void CancelVoiceInteraction()
    {
        _voiceAssistant?.CancelInteraction();
        if (_voiceBusy) _voiceState = VoiceAssistantState.Cancelling;
        UpdateOrbState();
    }

    private void NotifyVoiceCommands()
    {
        StartVoiceAssistantCommand.NotifyCanExecuteChanged();
        StopVoiceAssistantCommand.NotifyCanExecuteChanged();
        CancelVoiceInteractionCommand.NotifyCanExecuteChanged();
    }

    private void ShowVoice(VoiceAssistantStatus status, long revision)
    {
        if (_disposed || revision != _voiceRevision || status.Sequence <= _voiceSequence) return;
        _voiceSequence = status.Sequence;
        _voiceState = status.State;
        VoiceAssistantStatus = status.Message;
        UpdateOrbState();
    }

    private bool ApplyVoiceOrb()
    {
        if (!_voiceBusy && _voiceState != VoiceAssistantState.Error) return false;
        if (_activeConversation?.Generation is not null && !_voiceSubmitting) return false;
        OrbState = _voiceState switch
        {
            VoiceAssistantState.Waiting => AIOrbState.Waiting,
            VoiceAssistantState.Listening => AIOrbState.Listening,
            VoiceAssistantState.Verifying => AIOrbState.Verifying,
            VoiceAssistantState.Transcribing => AIOrbState.Transcribing,
            VoiceAssistantState.Generating => AIOrbState.Thinking,
            VoiceAssistantState.Synthesizing => AIOrbState.Thinking,
            VoiceAssistantState.Speaking => AIOrbState.Speaking,
            VoiceAssistantState.Cancelling => AIOrbState.Stopping,
            VoiceAssistantState.Error => AIOrbState.Error,
            VoiceAssistantState.Disabled => AIOrbState.Disabled,
            _ => AIOrbState.Idle
        };
        return true;
    }
}
