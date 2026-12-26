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
        _ => "Ollama could not complete the request."
    };
}
