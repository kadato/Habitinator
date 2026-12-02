using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public interface IAiAssistantService
{
    Task<AiModelsResponse> GetModelsAsync(AiModelsRequest request, CancellationToken cancellationToken = default);

    Task<AiTestConnectionResponse> TestConnectionAsync(AiTestConnectionRequest request, CancellationToken cancellationToken = default);

    Task<AiChatResponse> SendChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);

    Task<AiBulkArchiveConfirmResponse> ConfirmBulkArchiveAsync(
        AiBulkArchiveConfirmRequest request,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<AiChatStreamEvent> StreamChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
