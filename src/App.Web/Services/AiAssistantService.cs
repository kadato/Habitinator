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

public sealed partial class AiAssistantService( // NOSONAR S107: DI constructor, each argument is a distinct registered service.
    BoardPersistenceService boards,
    BulkArchiveConfirmationService bulkArchiveConfirmations,
    ActivityStatisticsService stats,
    IHttpClientFactory httpFactory,
    IWebHostEnvironment environment,
    AiQuotaService quota,
    IOptions<AiQuotaOptions> quotaOptions,
    DemoGuestCloneService demoClones,
    IMemoryCache cache,
    ILogger<AiAssistantService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string ResponsesPath = "/responses";

    private const string ChatCompletionsPath = "/chat/completions";

    private const string InvalidItemIdMessage = "Error: valid itemId GUID is required.";

    private static class AiJsonKeys
    {
        public const string Content = "content";
        public const string Function = "function";
        public const string Error = "error";
        public const string Delta = "delta";
        public const string Arguments = "arguments";
        public const string Message = "message";
        public const string CallId = "call_id";
        public const string Assistant = "assistant";
        public const string ItemId = "itemId";
    }

    private const int MaxToolIterations = 5;

    private const int MaxCreateItemsBatch = 50;

    private const int MaxBulkItems = 50;

    /// <summary>Larger archives need a user confirmation from the tool card.</summary>
    private const int MaxUnconfirmedArchiveItems = 5;

    private const int MaxOutputTokens = 1024;

    private static readonly TimeSpan ModelListCacheLifetime = TimeSpan.FromHours(1);

    private static readonly HashSet<string> SharedKeyProviderHosts =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "opencode.ai",
        "openrouter.ai",
        "api.openai.com",
        "api.groq.com"
    ];

    public async Task<AiTestConnectionResponse> TestConnectionAsync(
        AiTestConnectionRequest request,
        Guid? userId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Endpoint))
        {
            return new AiTestConnectionResponse { Success = false, Message = Loc.System["Endpoint URL is required."] };
        }

        var model = NormalizeModelName(request.Model);
        var endpoint = ResolveEndpoint(request.Endpoint, model);
        var (apiKey, fromFallback) = ResolveApiKey(request.ApiKey, null);
        if (!IsEndpointAllowed(endpoint, fromFallback, out var endpointError))
        {
            return new AiTestConnectionResponse { Success = false, Message = endpointError };
        }

        if (fromFallback && userId is { } sharedKeyUserId)
        {
            var isGuest = await IsDemoGuestAsync(sharedKeyUserId, cancellationToken);
            if (isGuest && !quotaOptions.Value.AllowSharedKeyForGuests)
            {
                return new AiTestConnectionResponse
                {
                    Success = false,
                    Message = Loc.System["The shared AI key is not available in the demo. Add your own API key in Settings, under AI."]
                };
            }

            var quotaError = await quota.TryBeginRequestAsync(sharedKeyUserId, isGuest, cancellationToken);
            if (quotaError is not null)
            {
                return new AiTestConnectionResponse { Success = false, Message = quotaError };
            }
        }

        var isResponses = IsResponsesProtocol(model, endpoint);

        JsonNode payload;
        if (isResponses)
        {
            payload = new JsonObject
            {
                ["model"] = model,
                ["input"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "message",
                        ["role"] = "user",
                        ["content"] = "Hello! Please reply with 'OK'."
                    }
                },
                ["max_output_tokens"] = 60
            };
        }
        else
        {
            payload = new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = "Hello! Please reply with 'OK'."
                    }
                },
                ["max_tokens"] = 60
            };
        }

        var client = httpFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(45);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Content = new StringContent(payload.ToJsonString(), System.Text.Encoding.UTF8, "application/json");

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        httpRequest.Headers.TryAddWithoutValidation("User-Agent", "Habitinator/1.0");
        httpRequest.Headers.TryAddWithoutValidation("HTTP-Referer", "https://habitinator.app");
        httpRequest.Headers.TryAddWithoutValidation("X-Title", "Habitinator");
        httpRequest.Headers.TryAddWithoutValidation("x-opencode-session", $"ses_habitinator_{Guid.NewGuid():N}");

        var sw = Stopwatch.StartNew();
        try
        {
            using var httpResponse = await client.SendAsync(httpRequest, cancellationToken);
            sw.Stop();

            var responseBody = await httpResponse.Content.ReadAsStringAsync(cancellationToken);
            if (!httpResponse.IsSuccessStatusCode)
            {
                var errorMsg = ExtractErrorMessage(responseBody) ?? $"HTTP {(int)httpResponse.StatusCode} ({httpResponse.ReasonPhrase})";
                return new AiTestConnectionResponse
                {
                    Success = false,
                    Message = Loc.System["Connection failed: {0}", errorMsg],
                    LatencyMs = sw.ElapsedMilliseconds
                };
            }

            return new AiTestConnectionResponse
            {
                Success = true,
                Message = Loc.System["Connected successfully to {0} ({1}ms)", model, sw.ElapsedMilliseconds],
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiTestConnectionResponse
            {
                Success = false,
                Message = Loc.System["Request failed: {0}", ex.Message],
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
    }

    public async Task<AiChatResponse> ChatAsync(
        Guid userId,
        AiPreferences preferences,
        AiChatRequest request,
        CancellationToken cancellationToken = default)
    {
        var preparation = await PrepareChatAsync(userId, preferences, request, cancellationToken);
        if (preparation.Setup is not { } setup)
        {
            return new AiChatResponse
            {
                Success = false,
                Error = preparation.Error
            };
        }

        if (IsResponsesProtocol(setup.Model, setup.Endpoint))
        {
            return await ChatResponsesProtocolAsync(userId, setup, request, cancellationToken);
        }

        return await ChatCompletionsProtocolAsync(userId, setup, request, cancellationToken);
    }

    /// <summary>
    ///     Validates the endpoint, key, quota, and board context once for both the JSON and
    ///     streaming chat paths.
    /// </summary>
    private async Task<ChatPreparation> PrepareChatAsync(
        Guid userId,
        AiPreferences preferences,
        AiChatRequest request,
        CancellationToken cancellationToken)
    {
        var model = NormalizeModelName(!string.IsNullOrWhiteSpace(request.ModelOverride) ? request.ModelOverride : preferences.Model);
        var endpoint = ResolveEndpoint(
            !string.IsNullOrWhiteSpace(request.EndpointOverride) ? request.EndpointOverride : preferences.Endpoint,
            model);
        var (apiKey, fromFallback) = ResolveApiKey(request.ApiKeyOverride, preferences.ApiKey);

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return new ChatPreparation(null, Loc.System["AI Assistant endpoint is not configured. Open Settings and select AI Assistant."]);
        }

        if (!IsEndpointAllowed(endpoint, fromFallback, out var endpointError))
        {
            return new ChatPreparation(null, endpointError);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ChatPreparation(
                null,
                Loc.System["AI Assistant API key is not configured. Open Settings and select AI Assistant to provide your API key or configure OPENCODE_API_KEY in the environment."]);
        }

        if (fromFallback)
        {
            var isGuest = await IsDemoGuestAsync(userId, cancellationToken);
            if (isGuest && !quotaOptions.Value.AllowSharedKeyForGuests)
            {
                return new ChatPreparation(
                    null,
                    Loc.System["The shared AI key is not available in the demo. Add your own API key in Settings, under AI."]);
            }

            var quotaError = await quota.TryBeginRequestAsync(userId, isGuest, cancellationToken);
            if (quotaError is not null)
            {
                return new ChatPreparation(null, quotaError);
            }
        }

        var today = await boards.TodayAsync(userId, cancellationToken);
        var timeZoneLabel = !string.IsNullOrWhiteSpace(request.ClientTimeZoneId)
            ? request.ClientTimeZoneId.Trim()
            : null;
        var systemInstructions = BuildSystemPrompt(today, preferences.CustomInstructions, timeZoneLabel);
        return new ChatPreparation(new ChatSetup(model, endpoint, apiKey, fromFallback, systemInstructions), null);
    }

    private sealed record ChatSetup(
        string Model,
        string Endpoint,
        string ApiKey,
        bool SharedKey,
        string SystemInstructions);

    private sealed record ChatPreparation(ChatSetup? Setup, string? Error);
}
