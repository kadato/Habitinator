using System.Net;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.MAUI.Services;

public sealed class ApiAuthService
{
    private const string ApiAuthClientName = "apiAuth";

    private static readonly JsonSerializerOptions Serializer = JsonDefaults.Api;

    private readonly IHttpClientFactory _http;

    public ApiAuthService(IHttpClientFactory http)
    {
        _http = http;
    }

    public Task<LoginResponse?> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var client = _http.CreateClient(ApiAuthClientName);
        return PostLoginAsync(
            () => client.PostAsJsonAsync("api/auth/login", request, Serializer, cancellationToken),
            cancellationToken);
    }

    /// <summary>Sign in as the server-configured demo guest via JWT, same user as web guest-login.</summary>
    public Task<LoginResponse?> GuestJwtLoginAsync(CancellationToken cancellationToken = default)
    {
        var client = _http.CreateClient(ApiAuthClientName);
        return PostLoginAsync(
            () => client.PostAsync("api/auth/guest-jwt", null, cancellationToken),
            cancellationToken);
    }

    private static async Task<LoginResponse?> PostLoginAsync(
        Func<Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken)
    {
        try
        {
            using var res = await send();
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            return await res.Content.ReadFromJsonAsync<LoginResponse>(Serializer, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Offline, a stopped dev server, and a wrong Api:BaseUrl all end up here. A caller
            // shows the message, so the exception must not escape and leave the button spinning.
            return null;
        }
    }

    public async Task<RegistrationResult> RegisterAsync(
        RegisterRequest request,
        CancellationToken cancellationToken = default)
    {
        var client = _http.CreateClient(ApiAuthClientName);
        HttpResponseMessage res;
        try
        {
            res = await client.PostAsJsonAsync("api/auth/register", request, Serializer, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return new RegistrationResult(false, OtherError: Loc.System["Could not reach the server. Check the network and API base URL in settings."]);
        }
        catch (TaskCanceledException)
        {
            return new RegistrationResult(false, OtherError: Loc.System["The request was cancelled or timed out."]);
        }

        using (res)
        {
            if (res.IsSuccessStatusCode)
            {
                return new RegistrationResult(true);
            }

            if (res.StatusCode == HttpStatusCode.BadRequest)
            {
                var body = await res.Content.ReadAsStringAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(body))
                {
                    try
                    {
                        var list = JsonSerializer.Deserialize<List<string>>(body, Serializer);
                        if (list is { Count: > 0 })
                        {
                            return new RegistrationResult(false, ErrorDetails: list);
                        }
                    }
                    catch (JsonException)
                    {
                        // Fall back to general error if JSON parsing fails
                    }
                }

                return new RegistrationResult(false, OtherError: Loc.System["Registration was rejected. Check the email and password, then try again."]);
            }

            if ((int)res.StatusCode is >= 500 and <= 599)
            {
                return new RegistrationResult(
                    false,
                    OtherError: Loc.System["The server returned an error. Try again later, or check that the API is up to date and running."]);
            }

            return new RegistrationResult(
                false,
                OtherError: Loc.System["Registration failed (HTTP {0}). Check the API and try again.", (int)res.StatusCode]);
        }
    }

    public Task<bool> ForgotPasswordAsync(string email, CancellationToken cancellationToken = default)
    {
        var client = _http.CreateClient(ApiAuthClientName);
        return PostBooleanAsync(
            () => client.PostAsJsonAsync(
                "api/auth/forgot-password",
                new ForgotPasswordRequest(email),
                Serializer,
                cancellationToken));
    }

    public Task<bool> ResetPasswordAsync(string email, string token, string newPassword, CancellationToken cancellationToken = default)
    {
        var client = _http.CreateClient(ApiAuthClientName);
        return PostBooleanAsync(
            () => client.PostAsJsonAsync(
                "api/auth/reset-password",
                new ResetPasswordRequest(email, token, newPassword),
                Serializer,
                cancellationToken));
    }

    private static async Task<bool> PostBooleanAsync(Func<Task<HttpResponseMessage>> send)
    {
        try
        {
            using var res = await send();
            return res.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
