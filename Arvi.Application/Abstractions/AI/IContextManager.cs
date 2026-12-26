using Arvi.Application.Contracts.AI;
using Arvi.Domain.Entities;

namespace Arvi.Application.Abstractions.AI;

public interface ITokenEstimator
{
    int Estimate(string text);
}

public interface IContextManager
{
    ContextBuildResult Build(Conversation conversation, string systemPrompt, LLMGenerationOptions options, int? modelContext = null);
}

public sealed record ContextBudget(int ContextLength, int ReservedOutput, int SafetyMargin, int EstimatedPrompt, int IncludedTurns);
public sealed record ContextBuildResult(IReadOnlyList<LLMMessage> Messages, ContextBudget Budget);
