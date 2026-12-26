using Arvi.Application.Contracts.AI;

namespace Arvi.Application.Exceptions;

public sealed class LLMException(LLMErrorCode code) : Exception(MessageFor(code))
{
    public LLMErrorCode Code { get; } = code;

    private static string MessageFor(LLMErrorCode code) => code switch
    {
        LLMErrorCode.RuntimeUnavailable or LLMErrorCode.ConnectionFailed => "Cannot connect to local Ollama. Start Ollama and refresh.",
        LLMErrorCode.ModelNotFound => "The selected local model is unavailable. Refresh or choose an installed model.",
        LLMErrorCode.ModelLoadFailed => "Ollama could not load the selected model.",
        LLMErrorCode.InsufficientResources => "Ollama reported insufficient memory or resources.",
        LLMErrorCode.InvalidRequest => "The local inference request exceeded a limit or was invalid.",
        LLMErrorCode.RequestTimeout => "The local runtime timed out.",
        LLMErrorCode.RequestCancelled => "Generation was stopped.",
        LLMErrorCode.InvalidResponse => "Ollama returned an unexpected response.",
        LLMErrorCode.StreamInterrupted => "The local response was interrupted.",
        LLMErrorCode.QueueFull => "The inference queue is full. Try again after a request finishes.",
        LLMErrorCode.QueueTimeout => "The request expired while waiting in the inference queue.",
        LLMErrorCode.SchedulerUnavailable => "Wait for active inference to finish before loading or unloading a model.",
        LLMErrorCode.SchedulerShuttingDown => "Inference is stopping because Arvi is closing.",
        LLMErrorCode.ContextLimitExceeded => "The prompt and reserved answer do not fit. Shorten the prompt or choose a larger context.",
        LLMErrorCode.InvalidModelConfiguration => "Check the model name, generation limits and prompt selection.",
        LLMErrorCode.InvalidPromptTemplate => "Enter a unique template name and up to 4,000 characters of prompt text.",
        LLMErrorCode.ConfigurationPersistenceFailed => "Inference settings could not be accessed. Check Data & Storage.",
        LLMErrorCode.TemplateInUse => "Built-in templates and templates assigned to a model cannot be deleted.",
        _ => "Ollama could not complete the request."
    };
}
