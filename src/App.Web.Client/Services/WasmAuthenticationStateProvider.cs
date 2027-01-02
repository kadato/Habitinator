using System.Net;
using System.Security.Claims;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace App.Web.Client.Services;

internal sealed class WasmAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private readonly IHttpClientFactory _http;
    private readonly PersistentComponentState _state;
    private readonly IJSRuntime _js;
    private readonly ILogger<WasmAuthenticationStateProvider> _logger;
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private AuthenticationState? _cache;

    public WasmAuthenticationStateProvider(
        IHttpClientFactory http,
        PersistentComponentState state,
        IJSRuntime js,
        ILogger<WasmAuthenticationStateProvider> logger)
    {
        _http = http;
        _state = state;
        _js = js;
        _logger = logger;
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "PersistentComponentState 11.0 exposes only the JSON overloads. AuthStatusDto is rooted in TrimmerRoots.xml.")]
    private AuthStatusDto? TakePersistedStatus()
        => _state.TryTakeFromJson<AuthStatusDto>("auth_state", out var status) ? status : null;

    private HttpClient Client => _http.CreateClient("api");

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (_cache is not null)
        {
            return _cache;
        }

        // The shell may come from the service worker cache and predate the sign-in.
        // The local identity is the only way to render the app user's board offline.
        var cachedEmail = await ReadCachedEmailAsync();
        var online = await IsOnlineAsync();

        // 1. A server-rendered authenticated state is the freshest answer.
        var status = TakePersistedStatus();
        if (status is { IsAuthenticated: true, Email: not null })
        {
            await SetLocalOnlyFlagAsync(false);
            await WriteCachedEmailAsync(status.Email);
            _cache = CreateAuthenticationState(status);
            return _cache;
        }

        // 1b. Local-only mode stays on this device with no auth API calls.
        if (await ReadLocalOnlyFlagAsync())
        {
            _cache = CreateLocalOnlyAuthenticationState();
            return _cache;
        }

#if HABITINATOR_STANDALONE
        // Standalone static builds have no same-origin API. When no custom server URL
        // is set, start in local-only mode so first load skips auth API calls.
        if (!await HasCustomServerUrlAsync())
        {
            await SetLocalOnlyFlagAsync(true);
            _cache = CreateLocalOnlyAuthenticationState();
            return _cache;
        }
#endif

        // 2. Offline. The cached shell may have been rendered for an anonymous
        // visitor, so the local identity keeps the board available.
        if (!online)
        {
            _cache = CreateAuthenticationState(cachedEmail is null
                ? new AuthStatusDto(false, null)
                : new AuthStatusDto(true, cachedEmail));
            return _cache;
        }

        // 3. Local-first. The cached identity paints immediately and the status
        // endpoint confirms it in the background. This avoids holding the first
        // paint for a server round trip on every reload.
        if (cachedEmail is not null)
        {
            _cache = CreateAuthenticationState(new AuthStatusDto(true, cachedEmail));
            _ = VerifyStatusInBackgroundAsync();
            return _cache;
        }

        // 4. No local identity. Ask the server, even when the cached shell was
        // rendered anonymous, so a valid cookie is not ignored.
        try
        {
            // This call runs before the app can show the authorized tree when
            // prerendered state is missing. The timeout keeps a stalled call
            // from holding the app on the loading screen.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            status = await Client.GetFromJsonAsync("api/auth/status", SharedJson.Info<AuthStatusDto>(), cts.Token);
            if (status is not null)
            {
                if (status.IsAuthenticated && status.Email is not null)
                {
                    await WriteCachedEmailAsync(status.Email);
                }
                else
                {
                    await ClearCachedEmailAsync();
                }

                _cache = CreateAuthenticationState(status);
                return _cache;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Auth status check failed. The app falls back to the local identity.");
        }

        _cache = CreateAuthenticationState(new AuthStatusDto(false, null));
        return _cache;
    }

    /// <summary>
    ///     Confirms the cached identity without holding the first paint. A failed
    ///     check keeps the local board. A real sign-out clears it.
    /// </summary>
    private async Task VerifyStatusInBackgroundAsync()
    {
        AuthStatusDto? status;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            status = await Client.GetFromJsonAsync("api/auth/status", SharedJson.Info<AuthStatusDto>(), cts.Token);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            // A 401 here means the server rejected the session cookie. The cookie expired,
            // or the account row is gone. It does not mean a network failure. Keeping the
            // local identity would loop a 401 on every sync call until the page reloads.
            await ExpireSessionAsync();
            return;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background auth status check failed. Keeping the local identity.");
            return;
        }

        if (status is null)
        {
            return;
        }

        await _stateGate.WaitAsync();
        try
        {
            if (await IsLocalOnlyActiveAsync())
            {
                return;
            }

            if (status.IsAuthenticated && status.Email is not null)
            {
                await WriteCachedEmailAsync(status.Email);
                if (!string.Equals(_cache?.User.Identity?.Name, status.Email, StringComparison.Ordinal))
                {
                    _cache = CreateAuthenticationState(status);
                    NotifyAuthenticationStateChanged(Task.FromResult(_cache));
                }

                return;
            }

            await ClearCachedEmailAsync();
            if (_cache?.User.Identity?.IsAuthenticated == true)
            {
                _cache = CreateAuthenticationState(status);
                NotifyAuthenticationStateChanged(Task.FromResult(_cache));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background auth status check failed. Keeping the local identity.");
        }
        finally
        {
            _stateGate.Release();
        }
    }

    /// <summary>
    ///     Drops the cached identity after an API call comes back 401. Local board and
    ///     settings data stays keyed by email and returns after the next sign-in.
    ///     Mirrors the MAUI session handler.
    /// </summary>
    public async Task ExpireSessionAsync()
    {
        await _stateGate.WaitAsync();
        try
        {
            if (await IsLocalOnlyActiveAsync())
            {
                return;
            }

            var wasAuthenticated = _cache?.User.Identity?.IsAuthenticated == true;
            _cache = CreateAuthenticationState(new AuthStatusDto(false, null));
            await ClearCachedEmailAsync();
            if (wasAuthenticated)
            {
                NotifyAuthenticationStateChanged(Task.FromResult(_cache));
            }
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task EnterLocalOnlyModeAsync()
    {
        await _stateGate.WaitAsync();
        try
        {
            await SetLocalOnlyFlagAsync(true);
            _cache = CreateLocalOnlyAuthenticationState();
            NotifyAuthenticationStateChanged(Task.FromResult(_cache));
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public async Task ExitLocalOnlyModeAsync()
    {
        await _stateGate.WaitAsync();
        try
        {
            await SetLocalOnlyFlagAsync(false);
            _cache = CreateAuthenticationState(new AuthStatusDto(false, null));
            NotifyAuthenticationStateChanged(Task.FromResult(_cache));
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private bool IsLocalOnlyCached => _cache?.User.Identity?.AuthenticationType == "local";

    private async Task<bool> IsLocalOnlyActiveAsync() =>
        IsLocalOnlyCached || await ReadLocalOnlyFlagAsync();

    private async Task<string?> ReadCachedEmailAsync()
    {
        var email = await InvokeJsAsync<string?>(
            "habitinatorAuthIdentity.get",
            null,
            "The local identity could not be read.");
        return string.IsNullOrWhiteSpace(email) ? null : email;
    }

    private Task WriteCachedEmailAsync(string email) =>
        InvokeVoidJsAsync("habitinatorAuthIdentity.set", "The local identity could not be saved.", email);

    private Task ClearCachedEmailAsync() =>
        InvokeVoidJsAsync("habitinatorAuthIdentity.clear", "The local identity could not be cleared.");

    private Task<bool> ReadLocalOnlyFlagAsync() =>
        InvokeJsAsync("habitinatorAuthIdentity.isLocalOnly", false, "Local-only state could not be read.");

#if HABITINATOR_STANDALONE
    private async Task<bool> HasCustomServerUrlAsync()
    {
        var url = await InvokeJsAsync<string?>(
            "habitinatorAuthIdentity.getServerUrl",
            null,
            "Custom server URL could not be read.");
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
#endif

    private Task SetLocalOnlyFlagAsync(bool enabled) =>
        InvokeVoidJsAsync("habitinatorAuthIdentity.setLocalOnly", "Local-only state could not be saved.", enabled);

    private Task<bool> IsOnlineAsync() =>
        InvokeJsAsync("habitinatorAuthIdentity.isOnline", true, "Online state could not be read. The app tries the server.");

    private async Task<T> InvokeJsAsync<T>(string identifier, T fallback, string errorMessage, params object?[] args)
    {
        try
        {
            return _js is IJSInProcessRuntime sync
                ? sync.Invoke<T>(identifier, args)
                : await _js.InvokeAsync<T>(identifier, args);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Message}", errorMessage);
            return fallback;
        }
    }

    private async Task InvokeVoidJsAsync(string identifier, string errorMessage, params object?[] args)
    {
        try
        {
            if (_js is IJSInProcessRuntime sync)
            {
                sync.InvokeVoid(identifier, args);
            }
            else
            {
                await _js.InvokeVoidAsync(identifier, args);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{Message}", errorMessage);
        }
    }

    private static AuthenticationState CreateLocalOnlyAuthenticationState()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, LocalOnlyMode.Email),
            new Claim(ClaimTypes.Email, LocalOnlyMode.Email),
            new Claim(LocalOnlyMode.ClaimType, "true")
        ], "local");

        return new AuthenticationState(new ClaimsPrincipal(identity));
    }

    private static AuthenticationState CreateAuthenticationState(AuthStatusDto status)
    {
        if (status.IsAuthenticated && status.Email is not null)
        {
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, status.Email),
                new Claim(ClaimTypes.Email, status.Email)
            ], "cookie");

            return new AuthenticationState(new ClaimsPrincipal(identity));
        }

        return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stateGate.Dispose();
        }
    }
}
