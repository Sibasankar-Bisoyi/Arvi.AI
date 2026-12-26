using System.Globalization;
using System.Windows.Threading;
using Arvi.AI.Health;
using Arvi.AI.Ollama;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Abstractions.Persistence;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Services.Inference;
using Arvi.Application.Services.Prompts;
using Arvi.Desktop.Services;
using Arvi.Domain.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Arvi.Desktop.ViewModels;

public sealed record ModelChoice(string Name, string Label, LLMModelInfo? Runtime, ModelConfiguration? Saved, bool IsDefault);

public sealed partial class InferenceSettingsViewModel : BaseViewModel, IDisposable
{
    private readonly LLMHealthService _health;
    private readonly OllamaOptions _options;
    private readonly IInferenceScheduler _scheduler;
    private readonly InferencePreferences _preferences;
    private readonly IModelConfigurationRepository _models;
    private readonly IPromptTemplateRepository _prompts;
    private readonly ISettingsDialogs _dialogs;
    private readonly DispatcherTimer _timer;
    private bool _loading;
    private bool _modelDirty;
    private bool _promptDirty;
    private bool _queueDirty;

    public InferenceSettingsViewModel(LLMHealthService health, OllamaOptions options, IInferenceScheduler scheduler,
        InferencePreferences preferences, IModelConfigurationRepository models, IPromptTemplateRepository prompts, ISettingsDialogs dialogs)
    {
        _health = health;
        _options = options;
        _scheduler = scheduler;
        _preferences = preferences;
        _models = models;
        _prompts = prompts;
        _dialogs = dialogs;
        _capacity = scheduler.Snapshot.Capacity.ToString(CultureInfo.CurrentCulture);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshIndicators();
        PropertyChanged += (_, args) =>
        {
            if (_loading) return;
            switch (args.PropertyName)
            {
                case nameof(DisplayName) or nameof(DefaultModel) or nameof(Context) or nameof(Output) or
                    nameof(Temperature) or nameof(TopP) or nameof(TopK) or nameof(Penalty) or nameof(KeepAlive) or
                    nameof(Timeout) or nameof(Reasoning) or nameof(ModelTemplate):
                    _modelDirty = true;
                    break;
                case nameof(PromptName) or nameof(PromptContent): _promptDirty = true; break;
                case nameof(Capacity): _queueDirty = true; break;
                default: return;
            }
            NotifyEditor();
        };
    }

    private string? _lastQueue;
    private string? _lastRuntime;
    private string? _lastModel;

    private void RefreshIndicators()
    {
        NotifyChanged(ref _lastQueue, QueueStatus, nameof(QueueStatus));
        NotifyChanged(ref _lastRuntime, RuntimeStatus, nameof(RuntimeStatus));
        NotifyChanged(ref _lastModel, ModelDetails, nameof(ModelDetails));
    }

    private void NotifyChanged(ref string? previous, string value, string property)
    {
        if (previous == value) return;
        previous = value;
        OnPropertyChanged(property);
    }

    public string Endpoint => _options.BaseAddress;
    public string RuntimeStatus => _health.Snapshot.Health is { Available: true, Version: { } version }
        ? $"Connected to Ollama {version}" : "Local Ollama unavailable";
    public string QueueStatus
    {
        get
        {
            var state = _scheduler.Snapshot;
            return $"{state.Active} of 1 active, {state.Waiting} of {state.Capacity} waiting. " +
                $"{state.Completed} completed, {state.Failed} failed or timed out, {state.Cancelled} cancelled, {state.Rejected} rejected.";
        }
    }
    public string ModelDetails
    {
        get
        {
            if (SelectedModel is not { } item) return "";
            var info = _health.Snapshot.Models.FirstOrDefault(model => model.Name == item.Name);
            return info is null ? "Model unavailable in the local inventory." :
                $"{ModelSize(info.Bytes)} | {info.Quantization ?? "Unknown quantization"} | " +
                $"{info.Parameters ?? "Unknown parameters"} | {(info.Loaded == true ? "Loaded" : "Unloaded")}";
        }
    }
    public bool SupportsReasoning => SelectedModel?.Runtime?.Capabilities?.Contains("thinking") == true;
    public string? DefaultPromptName { get; private set; }
    public bool HasDrafts => _modelDirty || _promptDirty || _queueDirty;
    public bool CanEditSettings => !Busy;
    public bool CanSelectModel => !_modelDirty && !Busy;
    public bool CanSelectPrompt => !_promptDirty && !Busy;
    public bool CanEditModel => SelectedModel is not null && !Busy;
    public bool CanSaveModel => CanEditModel && ModelValidation is null;
    public bool CanSaveQueue => !Busy && int.TryParse(Capacity, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value)
        && value is >= 1 and <= 20;
    public string? ModelValidation
    {
        get
        {
            if (SelectedModel is null) return null;
            try { BuildModel(); return null; }
            catch (LLMException error) { return error.Message; }
        }
    }

    private static string ModelSize(long? bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes.Value / 1_000_000_000d:0.##} GB",
        >= 1_000_000 => $"{bytes.Value / 1_000_000d:0.#} MB",
        >= 1_000 => $"{bytes.Value / 1_000d:0.#} kB",
        >= 0 => $"{bytes} B",
        _ => "Unknown size"
    };
    public bool CanSwitchInventory => !HasDrafts && !Busy;
    public bool CanResetPrompt => SelectedPrompt?.BuiltIn == true && !Busy;
    public bool CanDeletePrompt => SelectedPrompt is { BuiltIn: false } && !Busy;

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private IReadOnlyList<ModelChoice> _modelChoices = [];
    [ObservableProperty] private IReadOnlyList<PromptTemplate> _templates = [];
    [ObservableProperty] private ModelChoice? _selectedModel;
    [ObservableProperty] private PromptTemplate? _selectedPrompt;
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private bool _defaultModel;
    [ObservableProperty] private string _context = "";
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _temperature = "";
    [ObservableProperty] private string _topP = "";
    [ObservableProperty] private string _topK = "";
    [ObservableProperty] private string _penalty = "";
    [ObservableProperty] private string _keepAlive = "";
    [ObservableProperty] private string _timeout = "";
    [ObservableProperty] private bool _reasoning;
    [ObservableProperty] private Guid? _modelTemplate;
    [ObservableProperty] private string _promptName = "";
    [ObservableProperty] private string _promptContent = "";
    [ObservableProperty] private string _capacity;

    partial void OnBusyChanged(bool value) => NotifyEditor();
    partial void OnSelectedModelChanged(ModelChoice? value) { if (!_loading) LoadModel(); }
    partial void OnSelectedPromptChanged(PromptTemplate? value) { if (!_loading) LoadPrompt(); }

    public void SetActive(bool active)
    {
        if (active)
        {
            _timer.Start();
            if (ModelChoices.Count == 0 && CanSwitchInventory) RefreshCommand.Execute(null);
        }
        else _timer.Stop();
    }

    private void NotifyEditor()
    {
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(CanSelectModel));
        OnPropertyChanged(nameof(CanSelectPrompt));
        OnPropertyChanged(nameof(CanEditModel));
        OnPropertyChanged(nameof(ModelValidation));
        SaveModelCommand.NotifyCanExecuteChanged();
        SaveQueueCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSwitchInventory));
        OnPropertyChanged(nameof(HasDrafts));
        OnPropertyChanged(nameof(SupportsReasoning));
        OnPropertyChanged(nameof(ModelDetails));
        OnPropertyChanged(nameof(CanResetPrompt));
        OnPropertyChanged(nameof(CanDeletePrompt));
    }

    [RelayCommand]
    private Task RefreshAsync() => CanSwitchInventory ? RunAsync(async () =>
    {
        await _preferences.RestoreQueueAsync();
        await _health.RefreshAsync();
        await ReloadAsync();
        Status = "Runtime and saved settings refreshed.";
    }) : Task.CompletedTask;

    private async Task ReloadAsync(string? model = null, Guid? prompt = null)
    {
        model ??= SelectedModel?.Name;
        prompt ??= SelectedPrompt?.Id;
        var saved = await _models.ListAsync();
        var installed = _health.Snapshot.Models;
        var names = installed.Select(item => item.Name).Concat(saved.Select(item => item.Model)).Distinct().ToArray();
        var defaultName = await _preferences.DefaultModelAsync();
        var choices = names.Select(name =>
        {
            var profile = saved.FirstOrDefault(item => item.Model == name);
            var runtime = installed.FirstOrDefault(item => item.Name == name);
            var label = (profile?.DisplayName ?? name) + (name == defaultName ? " (default)" : "") +
                (runtime is null ? " (unavailable)" : "");
            return new ModelChoice(name, label, runtime, profile, name == defaultName);
        }).ToArray();
        var templates = await _prompts.ListAsync();
        DefaultPromptName = (await _prompts.GetDefaultAsync())?.Name;
        OnPropertyChanged(nameof(DefaultPromptName));
        var preserveModel = _modelDirty;
        var preservePrompt = _promptDirty;
        var templateDraft = ModelTemplate;
        _loading = true;
        ModelChoices = choices;
        Templates = templates;
        SelectedModel = choices.FirstOrDefault(item => item.Name == model) ??
            choices.FirstOrDefault(item => item.Name == defaultName) ?? choices.FirstOrDefault();
        SelectedPrompt = templates.FirstOrDefault(item => item.Id == prompt) ?? (preservePrompt ? null : templates.FirstOrDefault());
        if (preserveModel) ModelTemplate = templateDraft;
        if (!_queueDirty) Capacity = Format(_scheduler.Snapshot.Capacity);
        _loading = false;
        if (!preserveModel) LoadModel();
        if (!preservePrompt) LoadPrompt();
        OnPropertyChanged(nameof(RuntimeStatus));
        OnPropertyChanged(nameof(QueueStatus));
    }

    private void LoadModel(bool reset = false)
    {
        _loading = true;
        if (SelectedModel is { } item)
        {
            var value = (!reset ? item.Saved : null) ?? _preferences.DefaultsFor(item.Name);
            DisplayName = value.DisplayName;
            DefaultModel = item.IsDefault;
            Context = Format(value.ContextLength);
            Output = Format(value.MaxOutputTokens);
            Temperature = Format(value.Temperature);
            TopP = Format(value.TopP);
            TopK = Format(value.TopK);
            Penalty = Format(value.RepeatPenalty);
            KeepAlive = Format(value.KeepAliveSeconds);
            Timeout = Format(value.TimeoutSeconds);
            Reasoning = value.Reasoning;
            ModelTemplate = value.TemplateId;
        }
        _loading = false;
        _modelDirty = reset;
        NotifyEditor();
    }

    private void LoadPrompt(PromptTemplate? overrideValue = null)
    {
        var value = overrideValue ?? SelectedPrompt;
        _loading = true;
        PromptName = value?.Name ?? "";
        PromptContent = value?.Content ?? "";
        _loading = false;
        _promptDirty = overrideValue is not null;
        NotifyEditor();
    }

    [RelayCommand] private void ResetModel() => LoadModel(reset: true);
    [RelayCommand] private void DiscardModel() => LoadModel();

    [RelayCommand(CanExecute = nameof(CanSaveModel))]
    private Task SaveModelAsync() => RunAsync(SaveModelCoreAsync);

    private ModelConfiguration BuildModel()
    {
        if (SelectedModel is not { } item) throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
        var previous = item.Saved ?? _preferences.DefaultsFor(item.Name);
        var value = previous with
        {
            Digest = item.Runtime?.Digest ?? previous.Digest,
            DisplayName = DisplayName,
            IsDefault = DefaultModel,
            ContextLength = Integer(Context),
            MaxOutputTokens = Integer(Output),
            Temperature = Decimal(Temperature),
            TopP = Decimal(TopP),
            TopK = Integer(TopK),
            RepeatPenalty = Decimal(Penalty),
            KeepAliveSeconds = Integer(KeepAlive),
            TimeoutSeconds = Integer(Timeout),
            Reasoning = SupportsReasoning ? Reasoning : previous.Reasoning,
            TemplateId = ModelTemplate
        };
        if (item.Runtime?.ContextLength is { } max && value.ContextLength > max)
            throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
        InferenceSettingsValidation.Validate(value);
        return value;
    }

    private async Task SaveModelCoreAsync()
    {
        var value = BuildModel();
        await _preferences.SaveModelAsync(value);
        _modelDirty = false;
        await ReloadAsync(value.Model);
        Status = "Model configuration saved.";
    }

    [RelayCommand]
    private void NewPrompt()
    {
        SelectedPrompt = null;
        LoadPrompt(new(Guid.Empty, "", "", false));
    }

    [RelayCommand]
    private void ResetPrompt()
    {
        if (SelectedPrompt is { BuiltIn: true } prompt &&
            BuiltInPrompts.All.FirstOrDefault(item => item.Id == prompt.Id) is { } original)
            LoadPrompt(original);
    }

    [RelayCommand] private void DiscardPrompt() => LoadPrompt();

    [RelayCommand]
    private Task SavePromptAsync() => RunAsync(SavePromptCoreAsync);

    private async Task SavePromptCoreAsync()
    {
        var saved = await _prompts.SaveAsync(new(SelectedPrompt?.Id ?? Guid.Empty, PromptName, PromptContent,
            SelectedPrompt?.BuiltIn == true));
        _promptDirty = false;
        await ReloadAsync(prompt: saved.Id);
        Status = "Prompt template saved.";
    }

    [RelayCommand]
    private Task DeletePromptAsync() => RunAsync(async () =>
    {
        if (!CanDeleteSelectedPrompt() || SelectedPrompt is not { } prompt) return;
        var confirm = new Views.ChoiceDialog("Delete prompt template", $"Delete '{prompt.Name}'?", "Delete", "Cancel", null)
        { Owner = System.Windows.Application.Current.MainWindow };
        if (confirm.ShowDialog() != true) return;
        await _prompts.DeleteAsync(prompt.Id);
        _promptDirty = false;
        await ReloadAsync();
        Status = "Prompt template deleted.";
    });

    [RelayCommand]
    private Task MakeDefaultPromptAsync() => RunAsync(async () =>
    {
        if (_promptDirty || SelectedPrompt is not { } prompt)
            throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
        await _prompts.SetDefaultAsync(prompt.Id);
        DefaultPromptName = prompt.Name;
        OnPropertyChanged(nameof(DefaultPromptName));
        Status = "Default prompt template saved.";
    });

    [RelayCommand] private void UseDefaultPrompt() => ModelTemplate = null;

    private bool CanDeleteSelectedPrompt() => SelectedPrompt is { BuiltIn: false };

    [RelayCommand(CanExecute = nameof(CanSaveQueue))]
    private Task SaveQueueAsync() => RunAsync(SaveQueueCoreAsync);

    private async Task SaveQueueCoreAsync()
    {
        await _preferences.SaveQueueAsync(Integer(Capacity));
        _queueDirty = false;
        OnPropertyChanged(nameof(QueueStatus));
        Status = "Queue capacity saved.";
    }

    public async Task<bool> TryLeaveAsync()
    {
        if (Busy) return false;
        if (!HasDrafts) return true;
        switch (_dialogs.ConfirmLeave())
        {
            case LeaveSettingsChoice.Discard:
                LoadModel();
                LoadPrompt();
                _loading = true;
                Capacity = Format(_scheduler.Snapshot.Capacity);
                _loading = false;
                _queueDirty = false;
                NotifyEditor();
                return true;
            case LeaveSettingsChoice.Save:
                await RunAsync(async () =>
                {
                    if (_promptDirty) await SavePromptCoreAsync();
                    if (_modelDirty) await SaveModelCoreAsync();
                    if (_queueDirty) await SaveQueueCoreAsync();
                });
                return !HasDrafts;
            default: return false;
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        Status = null;
        try { await action(); }
        catch (LLMException error) { Status = error.Message; }
        catch (Exception) { Status = new LLMException(LLMErrorCode.ConfigurationPersistenceFailed).Message; }
        finally { Busy = false; }
    }

    private static string Format<T>(T value) where T : IFormattable => value.ToString(null, CultureInfo.CurrentCulture);
    private static int Integer(string text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value)
        ? value : throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
    private static double Decimal(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
        ? value : throw new LLMException(LLMErrorCode.InvalidModelConfiguration);

    public void Dispose() => _timer.Stop();
}
