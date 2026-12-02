using App.Shared.RCL.Models;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    /// <summary>
    ///     Redeems the signed item list from a pending <c>bulk_archive</c> tool card. The model
    ///     cannot reach this method: only the drawer's confirm button posts the token.
    /// </summary>
    public async Task<AiBulkArchiveConfirmResponse> ConfirmBulkArchiveAsync(
        Guid userId,
        AiBulkArchiveConfirmRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!bulkArchiveConfirmations.TryResolve(request.Token, userId, out var itemIds))
        {
            return new AiBulkArchiveConfirmResponse
            {
                Success = false,
                Error = "This confirmation expired or was already used. Ask the assistant to prepare the archive again."
            };
        }

        try
        {
            var archived = await boards.BulkArchiveAsync(userId, itemIds, cancellationToken);
            return new AiBulkArchiveConfirmResponse
            {
                Success = true,
                ArchivedCount = archived.Count,
                Titles = [.. archived.Select(item => item.Title)]
            };
        }
        catch (KeyNotFoundException ex)
        {
            return new AiBulkArchiveConfirmResponse
            {
                Success = false,
                Error = $"{ex.Message}. Nothing was archived."
            };
        }
    }
}
