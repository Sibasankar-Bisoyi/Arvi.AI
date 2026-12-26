using System.Globalization;
using Arvi.Application.Abstractions.AI;
using Arvi.Application.Abstractions.Persistence;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Interfaces;
using Arvi.Application.Services.Prompts;
using Arvi.Domain.Entities;

namespace Arvi.Application.Services.Inference;

public sealed class InferencePreferences(IModelConfigurationRepository models, IPromptTemplateRepository prompts,
    IUserSettingsRepository settings, IInferenceScheduler scheduler, ModelConfiguration fallback)
{
    private const string QueueKey = "inference.queue-capacity";
    public event Action<string>? DefaultChanged;

    public ModelConfiguration DefaultsFor(string model) => fallback with { Model = model, DisplayName = model };

    public async Task<string> DefaultModelAsync(CancellationToken token = default) =>
        (await models.GetDefaultAsync(token).ConfigureAwait(false))?.Model ?? fallback.Model;

    public async Task<(ModelConfiguration Model, PromptTemplate Prompt)> ResolveAsync(string model, CancellationToken token)
    {
        var configuration = await models.FindAsync(model, token).ConfigureAwait(false) ?? DefaultsFor(model);
        var selected = configuration.TemplateId is { } id
            ? await prompts.FindAsync(id, token).ConfigureAwait(false)
            : await prompts.GetDefaultAsync(token).ConfigureAwait(false);
        var prompt = selected
            ?? throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
        InferenceSettingsValidation.Validate(configuration);
        InferenceSettingsValidation.Validate(prompt);
        return (configuration, BuiltInPrompts.ResolveInstructions(prompt));
    }

    public async Task<ModelConfiguration> SaveModelAsync(ModelConfiguration value, CancellationToken token = default)
    {
        var saved = await models.SaveAsync(value, token).ConfigureAwait(false);
        if (saved.IsDefault) DefaultChanged?.Invoke(saved.Model);
        return saved;
    }

    public async Task RestoreQueueAsync(CancellationToken token = default)
    {
        var persisted = await settings.GetAsync(QueueKey, token).ConfigureAwait(false);
        if (int.TryParse(persisted, CultureInfo.InvariantCulture, out var capacity) && capacity is >= 1 and <= 20)
            scheduler.SetCapacity(capacity);
    }

    public async Task SaveQueueAsync(int capacity, CancellationToken token = default)
    {
        if (capacity is < 1 or > 20) throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
        await settings.UpsertAsync(new Dictionary<string, string> { [QueueKey] = capacity.ToString(CultureInfo.InvariantCulture) }, token);
        scheduler.SetCapacity(capacity);
    }
}
