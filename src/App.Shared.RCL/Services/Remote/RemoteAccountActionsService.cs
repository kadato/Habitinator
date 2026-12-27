using System.Text.Json;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Remote;

public sealed class RemoteAccountActionsService : IAccountActionsService
{
    private readonly IHttpClientFactory _http;

    public RemoteAccountActionsService(IHttpClientFactory http)
    {
        _http = http;
    }

    private HttpClient Client => _http.CreateClient("api");

    public async Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        using var res = await Client.PostAsJsonAsync("api/account/change-password",
            new ChangePasswordRequest(currentPassword, newPassword), SharedJson.Info<ChangePasswordRequest>(), cancellationToken);
        if (res.IsSuccessStatusCode)
        {
            return;
        }

        // Model validation runs before the endpoint, so a short new password
        // never reaches Identity. Give the user a plain sentence instead of
        // the framework's field-name message.
        var detail = await ReadErrorDetailAsync(
            res,
            Loc.System["Password change failed. Check your current password."],
            "NewPassword",
            Loc.System["New password must be at least 8 characters."],
            cancellationToken);
        throw new InvalidOperationException(detail);
    }

    public async Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        using var res = await Client.PostAsJsonAsync(
            "api/account/delete",
            new DeleteAccountRequest(password),
            SharedJson.Info<DeleteAccountRequest>(),
            cancellationToken);
        if (res.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await ReadErrorDetailAsync(
            res,
            Loc.System["Account deletion failed. Check your current password."],
            "Password",
            Loc.System["Enter your current password."],
            cancellationToken);
        throw new InvalidOperationException(detail);
    }

    private static async Task<string> ReadErrorDetailAsync(
        HttpResponseMessage response,
        string defaultMessage,
        string fieldKey,
        string fieldMessage,
        CancellationToken cancellationToken)
    {
        var detail = defaultMessage;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = doc.RootElement;
            if (root.TryGetProperty("detail", out var element)
                && element.ValueKind == JsonValueKind.String
                && element.GetString() is { Length: > 0 } serverDetail)
            {
                detail = serverDetail;
            }
            else if (root.TryGetProperty("errors", out var errors)
                && errors.ValueKind == JsonValueKind.Object
                && errors.TryGetProperty(fieldKey, out var fieldErrors)
                && fieldErrors.ValueKind == JsonValueKind.Array
                && fieldErrors.GetArrayLength() > 0)
            {
                detail = fieldMessage;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Keep the default message when the body is missing or malformed.
        }

        return detail;
    }

    public async Task<CreateMcpTokenResponse> CreateMcpTokenAsync(CreateMcpTokenRequest? request = null, CancellationToken cancellationToken = default)
    {
        using var res = await Client.PostAsJsonAsync("api/account/mcp-token",
            request ?? new CreateMcpTokenRequest(), SharedJson.Info<CreateMcpTokenRequest>(), cancellationToken);
        res.EnsureSuccessStatusCode();
        var data = await res.Content.ReadFromJsonAsync(SharedJson.Info<CreateMcpTokenResponse>(), cancellationToken);
        return data ?? throw new InvalidOperationException("Failed to generate MCP token.");
    }

    public async Task<IReadOnlyList<McpTokenInfo>> ListMcpTokensAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.GetAsync("api/account/mcp-tokens", cancellationToken);
        res.EnsureSuccessStatusCode();
        var data = await res.Content.ReadFromJsonAsync(SharedJson.Info<List<McpTokenInfo>>(), cancellationToken);
        return data ?? [];
    }

    public async Task RevokeMcpTokenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var res = await Client.DeleteAsync($"api/account/mcp-tokens/{id:D}", cancellationToken);
        res.EnsureSuccessStatusCode();
    }

    public async Task RevokeAllMcpTokensAsync(CancellationToken cancellationToken = default)
    {
        using var res = await Client.PostAsync("api/account/mcp-tokens/revoke-all", null, cancellationToken);
        res.EnsureSuccessStatusCode();
    }
}
