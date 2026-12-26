using System.Net;
using System.Net.Sockets;
using Arvi.Application.Contracts.AI;
using Arvi.Application.Exceptions;

namespace Arvi.AI.Ollama;

internal static class OllamaErrorMapper
{
    public static LLMException FromStatus(HttpStatusCode status, string? error, bool loading = false)
    {
        if (status == HttpStatusCode.NotFound && error?.Contains("model", StringComparison.OrdinalIgnoreCase) == true)
            return new(LLMErrorCode.ModelNotFound);
        if (error?.Contains("out of memory", StringComparison.OrdinalIgnoreCase) == true ||
            error?.Contains("more system memory", StringComparison.OrdinalIgnoreCase) == true)
            return new(LLMErrorCode.InsufficientResources);
        return new(status switch
        {
            HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge => LLMErrorCode.InvalidRequest,
            >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => LLMErrorCode.InvalidResponse,
            _ when loading => LLMErrorCode.ModelLoadFailed,
            _ => LLMErrorCode.RuntimeError
        });
    }

    public static LLMException Connection(HttpRequestException error) =>
        new(error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused }
            ? LLMErrorCode.RuntimeUnavailable : LLMErrorCode.ConnectionFailed);
}
