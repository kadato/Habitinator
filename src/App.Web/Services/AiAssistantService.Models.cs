using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    /// <summary>
    ///     Asks the provider for the model ids it currently offers. If the provider
    ///     rejects the request or lists nothing, this method returns the built-in
    ///     catalog so the settings dropdown always has a usable list.
    /// </summary>
    public async Task<AiModelsResponse> GetModelsAsync(
        AiModelsRequest request,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        var provider = string.IsNullOrWhiteSpace(request.Provider) ? AiPreferences.DefaultProvider : request.Provider.Trim();
        var endpoint = string.IsNullOrWhiteSpace(request.Endpoint) ? AiPreferences.DefaultOpenCodeGoEndpoint : request.Endpoint.Trim();
        var (apiKey, fromFallback) = ResolveApiKey(request.ApiKey, null);

        if (!IsEndpointAllowed(endpoint, fromFallback, out var endpointError))
        {
            return CatalogModels(provider, endpointError);
        }

        if (fromFallback && userId is { } sharedKeyUserId)
        {
            var isGuest = await IsDemoGuestAsync(sharedKeyUserId, cancellationToken);
            if (isGuest && !quotaOptions.Value.AllowSharedKeyForGuests)
            {
                return CatalogModels(provider, Loc.System["Sign in with your own key to list the provider's models."]);
            }
        }

        var modelsUrl = AiProviderModelList.BuildModelsUrl(endpoint);
        var cacheKey = $"ai-models:{provider.ToLowerInvariant()}:{modelsUrl.ToLowerInvariant()}";
        if (cache.TryGetValue(cacheKey, out List<AiModelOption>? cached) && cached is { Count: > 0 })
        {
            return new AiModelsResponse { Success = true, Source = "provider", Models = cached };
        }

        try
        {
            var client = httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            using var httpRequest = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            AddProviderHeaders(httpRequest, apiKey);

            using var httpResponse = await client.SendAsync(httpRequest, cancellationToken);
            if (!httpResponse.IsSuccessStatusCode)
            {
                return CatalogModels(provider, Loc.System["The provider returned HTTP {0} for the model list.", (int)httpResponse.StatusCode]);
            }

            var body = await httpResponse.Content.ReadAsStringAsync(cancellationToken);
            var ids = AiProviderModelList.Parse(body);
            if (ids.Count == 0)
            {
                return CatalogModels(provider, Loc.System["The provider did not list any models."]);
            }

            var models = AiModelCatalog.MergeProviderModels(provider, ids);
            cache.Set(cacheKey, models, ModelListCacheLifetime);
            return new AiModelsResponse { Success = true, Source = "provider", Models = models };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            logger.LogDebug(ex, "Could not list AI models from {ModelsUrl}", modelsUrl);
            return CatalogModels(provider, Loc.System["The provider did not answer the model-list request."]);
        }
    }

    private static AiModelsResponse CatalogModels(string provider, string? error) => new()
    {
        Success = false,
        Source = "catalog",
        Models = [.. AiModelCatalog.GetModelsForProvider(provider)],
        Error = error
    };
}
