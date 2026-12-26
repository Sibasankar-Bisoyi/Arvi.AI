using Arvi.Application.Abstractions.Persistence;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Application.Services.Prompts;
using Arvi.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Arvi.Infrastructure.Persistence.Repositories;

internal sealed class ModelConfigurationRepository(DatabaseSession session) : IModelConfigurationRepository
{
    public Task<IReadOnlyList<ModelConfiguration>> ListAsync(CancellationToken token) =>
        session.ExecuteAsync<IReadOnlyList<ModelConfiguration>>(async (db, ct) =>
            await db.Set<ModelConfiguration>().AsNoTracking().OrderBy(model => model.DisplayName).ToListAsync(ct), token);

    public Task<ModelConfiguration?> FindAsync(string model, CancellationToken token) =>
        session.ExecuteAsync((db, ct) => db.Set<ModelConfiguration>().AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Provider == "ollama" && entry.Model == model, ct), token);

    public Task<ModelConfiguration?> GetDefaultAsync(CancellationToken token) =>
        session.ExecuteAsync((db, ct) => db.Set<ModelConfiguration>().AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.IsDefault, ct), token);

    public Task<ModelConfiguration> SaveAsync(ModelConfiguration value, CancellationToken token)
    {
        InferenceSettingsValidation.Validate(value);
        return session.ExecuteTransactionAsync(async (db, ct) =>
        {
            var set = db.Set<ModelConfiguration>();
            var previous = await set.SingleOrDefaultAsync(model => model.Provider == value.Provider && model.Model == value.Model, ct);
            if (value.Id != Guid.Empty && previous?.Id != value.Id)
                throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
            if (value.TemplateId is { } template &&
                !await db.Set<PromptTemplate>().AnyAsync(item => item.Id == template, ct))
                throw new LLMException(LLMErrorCode.InvalidPromptTemplate);

            var now = DateTime.UtcNow;
            var saved = value with
            {
                Id = previous?.Id ?? Guid.NewGuid(),
                CreatedUtc = previous?.CreatedUtc ?? now,
                UpdatedUtc = now,
                // Selecting another default is the only way to clear an existing default.
                IsDefault = value.IsDefault || previous?.IsDefault == true,
                DisplayName = value.DisplayName.Trim()
            };
            if (saved.IsDefault)
                await set.Where(model => model.IsDefault && model.Id != saved.Id)
                    .ExecuteUpdateAsync(update => update.SetProperty(model => model.IsDefault, false)
                        .SetProperty(model => model.UpdatedUtc, now), ct);
            if (previous is null) set.Add(saved);
            else db.Entry(previous).CurrentValues.SetValues(saved);
            await db.SaveChangesAsync(ct);
            return saved;
        }, token);
    }
}

internal sealed class PromptTemplateRepository(DatabaseSession session) : IPromptTemplateRepository
{
    public Task<IReadOnlyList<PromptTemplate>> ListAsync(CancellationToken token) =>
        session.ExecuteAsync<IReadOnlyList<PromptTemplate>>(async (db, ct) =>
            await db.Set<PromptTemplate>().AsNoTracking().OrderBy(template => template.Name).ToListAsync(ct), token);

    public Task<PromptTemplate?> FindAsync(Guid id, CancellationToken token) =>
        session.ExecuteAsync((db, ct) => db.Set<PromptTemplate>().AsNoTracking().SingleOrDefaultAsync(template => template.Id == id, ct), token);

    public Task<PromptTemplate> SaveAsync(PromptTemplate value, CancellationToken token)
    {
        InferenceSettingsValidation.Validate(value);
        return session.ExecuteTransactionAsync(async (db, ct) =>
        {
            var set = db.Set<PromptTemplate>();
            var existing = value.Id == Guid.Empty ? null : await set.FindAsync([value.Id], ct);
            if (value.Id != Guid.Empty && existing is null) throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
            var name = value.Name.Trim();
            if (await set.AnyAsync(template => template.Id != value.Id && template.Name == name, ct))
                throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
            var saved = new PromptTemplate(existing?.Id ?? Guid.NewGuid(), name, value.Content, existing?.BuiltIn == true);
            if (existing is null) set.Add(saved);
            else db.Entry(existing).CurrentValues.SetValues(saved);
            await db.SaveChangesAsync(ct);
            return saved;
        }, token);
    }

    private const string DefaultKey = "inference.default-prompt";

    public Task<PromptTemplate?> GetDefaultAsync(CancellationToken token) =>
        session.ExecuteAsync(async (db, ct) =>
        {
            var preference = await db.UserSettings.FindAsync([DefaultKey], ct);
            var id = Guid.TryParse(preference?.Value, out var saved) ? saved : BuiltInPrompts.Default.Id;
            return await db.Set<PromptTemplate>().AsNoTracking().SingleOrDefaultAsync(template => template.Id == id, ct);
        }, token);

    public async Task SetDefaultAsync(Guid id, CancellationToken token) =>
        await session.ExecuteTransactionAsync(async (db, ct) =>
        {
            if (!await db.Set<PromptTemplate>().AnyAsync(template => template.Id == id, ct))
                throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
            var preference = await db.UserSettings.FindAsync([DefaultKey], ct);
            if (preference is null)
                db.UserSettings.Add(new() { Key = DefaultKey, Value = id.ToString("D"), UpdatedAtUtc = DateTime.UtcNow });
            else
            {
                preference.Value = id.ToString("D");
                preference.UpdatedAtUtc = DateTime.UtcNow;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, token);

    public async Task DeleteAsync(Guid id, CancellationToken token) =>
        await session.ExecuteTransactionAsync(async (db, ct) =>
        {
            var template = await db.Set<PromptTemplate>().FindAsync([id], ct);
            if (template is null) return false;
            var preference = await db.UserSettings.FindAsync([DefaultKey], ct);
            if (template.BuiltIn || preference?.Value == id.ToString("D") || await db.Set<ModelConfiguration>().AnyAsync(model => model.TemplateId == id, ct))
                throw new LLMException(LLMErrorCode.TemplateInUse);
            db.Remove(template);
            await db.SaveChangesAsync(ct);
            return true;
        }, token);
}
