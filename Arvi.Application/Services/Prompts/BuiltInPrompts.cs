using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;
using Arvi.Domain.Entities;

namespace Arvi.Application.Services.Prompts;

public static class BuiltInPrompts
{
    private const string SeededDefault = "You are Arvi, a helpful local assistant. Give clear, accurate answers. Acknowledge uncertainty. Do not claim access to tools, files, internet services, or system resources you cannot access.";
    private const string DefaultInstructions = "You are Arvi.AI, a helpful, privacy-focused personal AI assistant. Give clear, accurate answers. Acknowledge uncertainty and be honest about your access to tools, files, and the internet.";

    public static IReadOnlyList<PromptTemplate> All { get; } = Array.AsReadOnly(new[]
    {
        Create("1", "Default Assistant", SeededDefault),
        Create("2", "Coding Assistant", "You are Arvi. Give concise programming help with correct, readable examples. State assumptions and limitations."),
        Create("3", "Summarization", "You are Arvi. Summarize the supplied text faithfully. Preserve key facts and distinguish uncertainty from fact."),
        Create("4", "Reasoning Assistant", "You are Arvi. Solve the question carefully. Give the answer and a concise explanation of the key steps."),
        Create("5", "Structured Output", "You are Arvi. Follow the user's requested output schema. If no format is specified, use concise, labeled sections.")
    });

    public static PromptTemplate Default => All[0];

    // Keep the persisted seed stable and preserve any edits to the built-in template.
    public static PromptTemplate ResolveInstructions(PromptTemplate prompt) =>
        prompt.Id == Default.Id && prompt.Content == SeededDefault
            ? prompt with { Content = DefaultInstructions }
            : prompt;
    private static PromptTemplate Create(string suffix, string name, string text) =>
        new(Guid.Parse("518355e3-9079-4e5b-9600-00000000000" + suffix), name, text, true);
}

public static class InferenceSettingsValidation
{
    public static void Validate(ModelConfiguration model)
    {
        if (model.Provider != "ollama" || string.IsNullOrWhiteSpace(model.Model) || model.Model.Length > 160 ||
            !System.Text.RegularExpressions.Regex.IsMatch(model.Model,
                @"\A(?:[a-zA-Z0-9][a-zA-Z0-9_.-]*/){0,2}[a-zA-Z0-9][a-zA-Z0-9_.-]*(?::[a-zA-Z0-9][a-zA-Z0-9_.-]*)?\z") ||
            model.Model.Contains("cloud", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(model.DisplayName) || model.DisplayName.Length > 120 ||
            model.Digest?.Length > 128 || model.ContextLength is < 512 or > 8192 ||
            model.MaxOutputTokens < 1 || model.MaxOutputTokens > model.ContextLength / 2 ||
            model.Temperature is not (>= 0 and <= 2) || model.TopP is not (> 0 and <= 1) ||
            model.TopK is < 1 or > 100 || model.RepeatPenalty is not (>= 0.5 and <= 2) ||
            model.KeepAliveSeconds is < 0 or > 3600 || model.TimeoutSeconds is < 1 or > 600)
            throw new LLMException(LLMErrorCode.InvalidModelConfiguration);
    }

    public static void Validate(PromptTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.Name) || template.Name.Trim().Length > 80 ||
            string.IsNullOrWhiteSpace(template.Content) || template.Content.Length > 4000)
            throw new LLMException(LLMErrorCode.InvalidPromptTemplate);
    }
}
