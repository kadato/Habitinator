using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Auth;
using App.Web.Data;

using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

internal sealed class WebAiAssistantService(
    AiAssistantService service,
    AuthenticationStateProvider authenticationStateProvider,
    IDbContextFactory<ApplicationDbContext> dbFactory,
    AiApiKeyProtector apiKeyProtector) : IAiAssistantService
{
    public async Task<AiModelsResponse> GetModelsAsync(
        AiModelsRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetAuthenticatedUserIdAsync();
        if (userId is null)
        {
            return new AiModelsResponse
            {
                Success = false,
                Source = "catalog",
                Models = [.. AiModelCatalog.GetModelsForProvider(request.Provider)],
                Error = "You must be signed in to list AI models."
            };
        }

        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            var saved = await LoadSavedAiPreferencesAsync(userId.Value, cancellationToken);
            request.ApiKey = apiKeyProtector.Unprotect(saved?.ApiKey);
        }

        return await service.GetModelsAsync(request, userId, cancellationToken);
    }

    public async Task<AiTestConnectionResponse> TestConnectionAsync(
        AiTestConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetAuthenticatedUserIdAsync();
        if (userId is null)
        {
            return await service.TestConnectionAsync(request, cancellationToken: cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            var saved = await LoadSavedAiPreferencesAsync(userId.Value, cancellationToken);
            request.ApiKey = apiKeyProtector.Unprotect(saved?.ApiKey);
        }

        return await service.TestConnectionAsync(request, userId.Value, cancellationToken);
    }

    public async Task<AiChatResponse> SendChatAsync(
        AiChatRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetAuthenticatedUserIdAsync();
        if (userId is null)
        {
            return new AiChatResponse
            {
                Success = false,
                Error = "You must be signed in to use the AI assistant."
            };
        }

        var preferences = AiPreferencesPrivacy.UnprotectForProvider(
            await LoadSavedAiPreferencesAsync(userId.Value, cancellationToken), apiKeyProtector);
        return await service.ChatAsync(userId.Value, preferences, request, cancellationToken);
    }

    public async Task<AiBulkArchiveConfirmResponse> ConfirmBulkArchiveAsync(
        AiBulkArchiveConfirmRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = await GetAuthenticatedUserIdAsync();
        if (userId is null)
        {
            return new AiBulkArchiveConfirmResponse
            {
                Success = false,
                Error = "You must be signed in to confirm a board action."
            };
        }

        return await service.ConfirmBulkArchiveAsync(userId.Value, request, cancellationToken);
    }

    public async IAsyncEnumerable<AiChatStreamEvent> StreamChatAsync(
        AiChatRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var userId = await GetAuthenticatedUserIdAsync();
        if (userId is null)
        {
            yield return new AiChatStreamEvent
            {
                Type = "error",
                Error = "You must be signed in to use the AI assistant."
            };
            yield break;
        }

        var preferences = AiPreferencesPrivacy.UnprotectForProvider(
            await LoadSavedAiPreferencesAsync(userId.Value, cancellationToken), apiKeyProtector);

        await foreach (var evt in service.StreamChatAsync(userId.Value, preferences, request, cancellationToken))
        {
            yield return evt;
        }
    }

    private async Task<Guid?> GetAuthenticatedUserIdAsync()
    {
        var state = await authenticationStateProvider.GetAuthenticationStateAsync();
        return AuthenticatedUserId.TryGet(state.User);
    }

    private async Task<AiPreferences?> LoadSavedAiPreferencesAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        return row?.UserPreferences?.Ai;
    }
}
