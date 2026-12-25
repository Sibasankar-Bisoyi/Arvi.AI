using Arvi.Application.Interfaces;
using Arvi.Domain.Entities;

namespace Arvi.AI.Services;

public sealed class MockChatResponseService(TimeProvider? clock = null) : IChatResponseService
{
    public async Task<string> GenerateResponseAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(900), clock ?? TimeProvider.System, cancellationToken)
            .ConfigureAwait(false);

        return "Arvi.AI's local AI engine is not configured yet. This is a simulated response used to test the chat interface.";
    }
}
