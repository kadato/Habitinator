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
    private HttpClient CreateProviderClient()
    {
        var client = httpFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        return client;
    }

    private static void AddProviderHeaders(HttpRequestMessage httpRequest, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        httpRequest.Headers.TryAddWithoutValidation("User-Agent", "Habitinator/1.0");
        httpRequest.Headers.TryAddWithoutValidation("HTTP-Referer", "https://habitinator.app");
        httpRequest.Headers.TryAddWithoutValidation("X-Title", "Habitinator");
        httpRequest.Headers.TryAddWithoutValidation("x-opencode-session", $"ses_habitinator_{Guid.NewGuid():N}");
    }

    private async Task<(JsonNode? Root, AiChatResponse? Failure)> PostProviderJsonAsync(
        HttpClient client,
        string endpoint,
        string apiKey,
        bool sharedKey,
        Guid userId,
        JsonObject requestBody,
        List<AiToolExecution> toolExecutions,
        CancellationToken cancellationToken)
    {
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Content = new StringContent(requestBody.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        AddProviderHeaders(httpRequest, apiKey);

        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await client.SendAsync(httpRequest, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to call AI provider at {Endpoint}", endpoint);
            return (null, new AiChatResponse
            {
                Success = false,
                Error = $"AI request failed: {ex.Message}",
                ToolExecutions = toolExecutions
            });
        }

        var responseJson = await httpResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!httpResponse.IsSuccessStatusCode)
        {
            var errorMsg = ExtractErrorMessage(responseJson) ?? $"HTTP {(int)httpResponse.StatusCode} ({httpResponse.ReasonPhrase})";
            return (null, new AiChatResponse
            {
                Success = false,
                Error = $"AI provider returned error: {errorMsg}",
                ToolExecutions = toolExecutions
            });
        }

        try
        {
            var root = JsonNode.Parse(responseJson);
            if (sharedKey)
            {
                var (inputTokens, outputTokens) = AiQuotaService.ReadUsage(root);
                await quota.RecordUsageAsync(userId, inputTokens, outputTokens, cancellationToken);
            }

            return (root, null);
        }
        catch (Exception ex)
        {
            return (null, new AiChatResponse
            {
                Success = false,
                Error = $"Failed to parse AI response: {ex.Message}",
                ToolExecutions = toolExecutions
            });
        }
    }

    private static bool IsResponsesProtocol(string model, string endpoint)
    {
        if (endpoint.Contains("/responses", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (model.StartsWith("muse-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string ResolveEndpoint(string endpoint, string model)
    {
        var trimmed = endpoint.Trim().TrimEnd('/');
        if (trimmed.Equals("https://opencode.ai/inference/v1", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://opencode.ai/inference/go/openai/v1";
        }

        if (IsResponsesProtocol(model, trimmed))
        {
            if (trimmed.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^"/chat/completions".Length] + "/responses";
            }
            return $"{trimmed}/responses";
        }
        else
        {
            if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
            if (trimmed.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^"/responses".Length] + "/chat/completions";
            }
            return $"{trimmed}/chat/completions";
        }
    }

    private static string NormalizeModelName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return AiPreferences.DefaultModel;
        }

        var trimmed = model.Trim();
        if (trimmed.StartsWith("opencode-go/", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed["opencode-go/".Length..];
        }

        return trimmed;
    }

    private (string Key, bool FromFallback) ResolveApiKey(string? explicitKey, string? preferencesKey)
    {
        if (!string.IsNullOrWhiteSpace(explicitKey))
        {
            return (explicitKey.Trim(), false);
        }
        if (!string.IsNullOrWhiteSpace(preferencesKey))
        {
            return (preferencesKey.Trim(), false);
        }

        var fallback = GetFallbackApiKey();
        return (fallback, !string.IsNullOrWhiteSpace(fallback));
    }

    /// <summary>
    ///     Rejects endpoint overrides that turn the server into an SSRF proxy or that
    ///     would send the shared operator key to an arbitrary host.
    /// </summary>
    private bool IsEndpointAllowed(string endpoint, bool fromFallback, out string error)
    {
        error = string.Empty;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            error = Loc.System["The AI endpoint is not a valid absolute URL."];
            return false;
        }

        var host = uri.DnsSafeHost;
        var isLocalDevTarget = environment.IsDevelopment()
            && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host is "127.0.0.1" or "::1");

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !isLocalDevTarget)
        {
            error = Loc.System["The AI endpoint must use HTTPS."];
            return false;
        }

        if (IPAddress.TryParse(host, out var address) && IsPrivateAddress(address) && !isLocalDevTarget)
        {
            error = Loc.System["The AI endpoint cannot target a private or loopback address."];
            return false;
        }

        if (!isLocalDevTarget
            && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)))
        {
            error = Loc.System["The AI endpoint cannot target a local address."];
            return false;
        }

        if (fromFallback && !SharedKeyProviderHosts.Contains(host))
        {
            error = Loc.System["The shared AI key can only be used with a supported provider endpoint. Add your own API key to use this endpoint."];
            return false;
        }

        return true;
    }

    private static bool IsPrivateAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address)
            || address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] switch
        {
            10 => true,
            127 => true,
            169 when bytes[1] == 254 => true,
            172 when bytes[1] is >= 16 and <= 31 => true,
            192 when bytes[1] == 168 => true,
            100 when bytes[1] is >= 64 and <= 127 => true,
            _ => false
        };
    }

    private async Task<bool> IsDemoGuestAsync(Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            return await demoClones.IsGuestAsync(userId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail toward the tighter guest quota when the account cannot be
            // checked. The chat needs the same database moments later anyway.
            logger.LogWarning(ex, "Could not check whether an AI user is the demo guest.");
            return true;
        }
    }

    private string GetFallbackApiKey()
    {
        if (!quotaOptions.Value.AllowSharedOperatorKey)
        {
            return string.Empty;
        }

        var env = Environment.GetEnvironmentVariable("OPENCODE_API_KEY");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        env = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        if (!environment.IsDevelopment())
        {
            // A deployed server must not discover keys by walking the filesystem.
            return string.Empty;
        }

        try
        {
            // Search upward from the current working directory.
            var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (dir is not null)
            {
                var envPath = Path.Combine(dir.FullName, ".env");
                if (File.Exists(envPath))
                {
                    var found = ParseApiKeyFromEnvFile(envPath);
                    if (!string.IsNullOrWhiteSpace(found))
                    {
                        return found;
                    }
                }
                dir = dir.Parent;
            }

            // Also search upward from the base directory.
            dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var envPath = Path.Combine(dir.FullName, ".env");
                if (File.Exists(envPath))
                {
                    var found = ParseApiKeyFromEnvFile(envPath);
                    if (!string.IsNullOrWhiteSpace(found))
                    {
                        return found;
                    }
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            // Ignore file access exceptions.
        }

        return string.Empty;
    }

    private static string? ParseApiKeyFromEnvFile(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("OPENCODE_API_KEY=", StringComparison.OrdinalIgnoreCase))
            {
                var val = trimmed["OPENCODE_API_KEY=".Length..].Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
        }
        return null;
    }

    private static string? ExtractErrorMessage(string responseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorProp))
            {
                if (errorProp.ValueKind == JsonValueKind.String)
                {
                    return errorProp.GetString();
                }
                if (errorProp.TryGetProperty("message", out var msgProp))
                {
                    return msgProp.GetString();
                }
            }
        }
        catch
        {
            // Ignore parse failures.
        }
        return null;
    }
}
