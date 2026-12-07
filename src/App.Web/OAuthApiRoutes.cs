using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Data;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;

namespace App.Web.Auth;

public static class OAuthApiRoutes
{
    private const string InvalidRequest = "invalid_request";
    private const string InvalidGrant = "invalid_grant";
    private const string RefreshTokenParam = "refresh_token";
    private const string ClientIdParam = "client_id";
    private const string RedirectUriParam = "redirect_uri";
    private const string DeviceCodeGrantType = "urn:ietf:params:oauth:grant-type:device_code";
    private const string ScopeParam = "scope";
    private const string HtmlContentType = "text/html; charset=utf-8";
    private const string AuthorizeTitleKey = "Authorize {0}";

    private static readonly string[] ResponseTypesSupported = ["code"];
    private static readonly string[] GrantTypesSupported = ["authorization_code", RefreshTokenParam, DeviceCodeGrantType];
    private static readonly string[] CodeChallengeMethodsSupported = ["S256"];
    private static readonly string[] TokenEndpointAuthMethodsSupported = ["none"];
    private static readonly string[] ScopesSupported = [McpTokenScopes.Full, McpTokenScopes.TrackingOnly, McpTokenScopes.ReadOnly];

    public static void MapOAuthRoutes(this IEndpointRouteBuilder endpoints)
    {
        // RFC 9728 Protected Resource Metadata
        endpoints.MapGet("/.well-known/oauth-protected-resource", GetProtectedResourceMetadata)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        endpoints.MapGet("/.well-known/oauth-protected-resource/mcp", GetProtectedResourceMetadata)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        // RFC 8414 Authorization Server Metadata
        endpoints.MapGet("/.well-known/oauth-authorization-server", GetAuthorizationServerMetadata)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        endpoints.MapGet("/.well-known/openid-configuration", GetAuthorizationServerMetadata)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        // RFC 7591 Dynamic Client Registration
        endpoints.MapPost("/oauth/register", RegisterClientAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        // OAuth 2.1 Authorization Endpoint (GET displays consent UI, POST processes consent)
        endpoints.MapGet("/oauth/authorize", AuthorizeGetAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        endpoints.MapPost("/oauth/authorize", AuthorizePostAsync)
            .RequireAuthorization("BoardOrJwt")
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        // OAuth 2.1 Token Endpoint
        endpoints.MapPost("/oauth/token", TokenAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        // RFC 8628 Device Authorization Grant (headless agents: no pasted secrets)
        endpoints.MapPost("/oauth/device/authorize", DeviceAuthorizeAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        endpoints.MapGet("/oauth/device", DeviceGetAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        endpoints.MapPost("/oauth/device/approve", DeviceApproveAsync)
            .RequireAuthorization("BoardOrJwt")
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        // RFC 7009 Token Revocation Endpoint
        endpoints.MapPost("/oauth/revoke", RevokeAsync)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");
    }

    private static IResult GetProtectedResourceMetadata(HttpContext context)
    {
        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/');
        return Results.Ok(new Dictionary<string, object?>
        {
            ["resource"] = $"{baseUrl}/mcp",
            ["authorization_servers"] = new[] { baseUrl },
            ["scopes_supported"] = ScopesSupported
        });
    }

    private static IResult GetAuthorizationServerMetadata(HttpContext context)
    {
        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/');
        return Results.Ok(new Dictionary<string, object?>
        {
            ["issuer"] = baseUrl,
            ["authorization_endpoint"] = $"{baseUrl}/oauth/authorize",
            ["token_endpoint"] = $"{baseUrl}/oauth/token",
            ["registration_endpoint"] = $"{baseUrl}/oauth/register",
            ["revocation_endpoint"] = $"{baseUrl}/oauth/revoke",
            ["response_types_supported"] = ResponseTypesSupported,
            ["grant_types_supported"] = GrantTypesSupported,
            ["code_challenge_methods_supported"] = CodeChallengeMethodsSupported,
            ["token_endpoint_auth_methods_supported"] = TokenEndpointAuthMethodsSupported,
            ["device_authorization_endpoint"] = $"{baseUrl}/oauth/device/authorize",
            ["device_verification_uri"] = $"{baseUrl}/oauth/device",
            ["scopes_supported"] = ScopesSupported
        });
    }

    private static IResult RegisterClientAsync(
        OAuthClientRegistrationRequest request,
        IOAuthService oauthService)
    {
        var client = oauthService.RegisterClient(request);
        var response = new OAuthClientRegistrationResponse(
            ClientId: client.ClientId,
            ClientName: client.ClientName,
            RedirectUris: client.RedirectUris,
            GrantTypes: GrantTypesSupported,
            ResponseTypes: ResponseTypesSupported,
            TokenEndpointAuthMethod: "none");

        return Results.Json(response, statusCode: (int)HttpStatusCode.Created);
    }

    private static async Task<IResult> AuthorizeGetAsync(
        HttpContext context,
        IOAuthService oauthService)
    {
        var responseType = context.Request.Query["response_type"].ToString();
        var clientId = context.Request.Query[ClientIdParam].ToString();
        var redirectUri = context.Request.Query[RedirectUriParam].ToString();
        var scope = context.Request.Query[ScopeParam].ToString();
        var state = context.Request.Query["state"].ToString();
        var codeChallenge = context.Request.Query["code_challenge"].ToString();
        var codeChallengeMethod = context.Request.Query["code_challenge_method"].ToString();

        var client = oauthService.GetClient(clientId);
        var validationError = ValidateAuthorizeRequest(client, responseType, redirectUri, codeChallenge, codeChallengeMethod, oauthService);
        if (validationError is not null)
        {
            return validationError;
        }

        var user = await EnsureAuthenticatedUserAsync(context);
        if (user?.Identity?.IsAuthenticated != true)
        {
            var returnUrl = context.Request.Path + context.Request.QueryString;
            return Results.LocalRedirect($"/auth/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        }

        var normalizedScope = McpTokenScopes.Normalize(string.IsNullOrWhiteSpace(scope) ? McpTokenScopes.Full : scope);
        var clientName = client?.ClientName ?? (string.IsNullOrWhiteSpace(clientId) ? "External AI Assistant" : clientId);
        var userName = user.Identity?.Name ?? "User";

        var html = RenderConsentHtml(
            clientName: clientName,
            clientId: clientId,
            redirectUri: redirectUri,
            scope: normalizedScope,
            state: state,
            codeChallenge: codeChallenge,
            userName: userName);

        return Results.Content(html, HtmlContentType);
    }

    private static IResult? ValidateAuthorizeRequest(
        OAuthClient? client,
        string responseType,
        string redirectUri,
        string codeChallenge,
        string codeChallengeMethod,
        IOAuthService oauthService)
    {
        if (string.IsNullOrWhiteSpace(redirectUri) || !oauthService.ValidateRedirectUri(client, redirectUri))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Invalid or missing redirect_uri." });
        }

        if (responseType != "code")
        {
            return Results.BadRequest(new { error = "unsupported_response_type", error_description = "Only 'code' response type is supported." });
        }

        if (string.IsNullOrWhiteSpace(codeChallenge) || !string.Equals(codeChallengeMethod, "S256", StringComparison.OrdinalIgnoreCase))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "code_challenge and code_challenge_method=S256 are required by OAuth 2.1." });
        }

        return null;
    }

    private static async Task<ClaimsPrincipal?> EnsureAuthenticatedUserAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            return context.User;
        }

        var cookieAuth = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookieAuth.Succeeded && cookieAuth.Principal is not null)
        {
            context.User = cookieAuth.Principal;
            return cookieAuth.Principal;
        }

        var jwtAuth = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (jwtAuth.Succeeded && jwtAuth.Principal is not null)
        {
            context.User = jwtAuth.Principal;
            return jwtAuth.Principal;
        }

        return null;
    }

    private static IResult AuthorizePostAsync(
        HttpContext context,
        IOAuthService oauthService)
    {
        var form = context.Request.Form;
        var action = form["action"].ToString();
        var clientId = form[ClientIdParam].ToString();
        var redirectUri = form[RedirectUriParam].ToString();
        var scope = form[ScopeParam].ToString();
        var state = form["state"].ToString();
        var codeChallenge = form["code_challenge"].ToString();

        var client = oauthService.GetClient(clientId);
        if (string.IsNullOrWhiteSpace(redirectUri) || !oauthService.ValidateRedirectUri(client, redirectUri))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Invalid redirect_uri." });
        }

        if (action == "deny")
        {
            var denyUrl = $"{redirectUri}?error=access_denied&error_description={Uri.EscapeDataString("The user denied the authorization request.")}";
            if (!string.IsNullOrWhiteSpace(state))
            {
                denyUrl += $"&state={Uri.EscapeDataString(state)}";
            }
            return Results.Redirect(denyUrl);
        }

        var userIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? context.User.FindFirst(AppClaims.Subject)?.Value;

        if (string.IsNullOrWhiteSpace(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        var clientName = client?.ClientName ?? (string.IsNullOrWhiteSpace(clientId) ? "External AI Assistant" : clientId);
        var normalizedScope = McpTokenScopes.Normalize(string.IsNullOrWhiteSpace(scope) ? McpTokenScopes.Full : scope);

        var code = oauthService.CreateAuthorizationCode(
            userId: userId,
            clientId: clientId,
            clientName: clientName,
            redirectUri: redirectUri,
            scope: normalizedScope,
            codeChallenge: codeChallenge);

        var targetUrl = $"{redirectUri}?code={Uri.EscapeDataString(code)}";
        if (!string.IsNullOrWhiteSpace(state))
        {
            targetUrl += $"&state={Uri.EscapeDataString(state)}";
        }

        return Results.Redirect(targetUrl);
    }

    private sealed record TokenRequest(
        string? GrantType,
        string? Code,
        string? RedirectUri,
        string? ClientId,
        string? CodeVerifier,
        string? RefreshToken,
        string? DeviceCode);

    private static async Task<TokenRequest> ReadTokenRequestAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.HasFormContentType)
        {
            return await ReadTokenRequestFromFormAsync(context, cancellationToken);
        }

        if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            return await ReadTokenRequestFromJsonAsync(context, cancellationToken);
        }

        return new TokenRequest(null, null, null, null, null, null, null);
    }

    private static async Task<TokenRequest> ReadTokenRequestFromFormAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var form = await context.Request.ReadFormAsync(cancellationToken);
        return new TokenRequest(
            GrantType: form["grant_type"].ToString(),
            Code: form["code"].ToString(),
            RedirectUri: form[RedirectUriParam].ToString(),
            ClientId: form[ClientIdParam].ToString(),
            CodeVerifier: form["code_verifier"].ToString(),
            RefreshToken: form[RefreshTokenParam].ToString(),
            DeviceCode: form["device_code"].ToString());
    }

    private static async Task<TokenRequest> ReadTokenRequestFromJsonAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
        var root = doc.RootElement;
        return new TokenRequest(
            GrantType: ReadString(root, "grant_type"),
            Code: ReadString(root, "code"),
            RedirectUri: ReadString(root, RedirectUriParam),
            ClientId: ReadString(root, ClientIdParam),
            CodeVerifier: ReadString(root, "code_verifier"),
            RefreshToken: ReadString(root, RefreshTokenParam),
            DeviceCode: ReadString(root, "device_code"));
    }

    private static string? ReadString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var value) ? value.GetString() : null;

    private static async Task<IResult> TokenAsync(
        HttpContext context,
        IOAuthService oauthService,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var request = await ReadTokenRequestAsync(context, cancellationToken);

        if (string.Equals(request.GrantType, "authorization_code", StringComparison.OrdinalIgnoreCase))
        {
            return await HandleAuthorizationCodeGrantAsync(request, oauthService, userManager, jwtTokenService, dbContext, cancellationToken);
        }

        if (string.Equals(request.GrantType, RefreshTokenParam, StringComparison.OrdinalIgnoreCase))
        {
            return await HandleRefreshTokenGrantAsync(request, oauthService, userManager, jwtTokenService, dbContext, cancellationToken);
        }

        if (string.Equals(request.GrantType, DeviceCodeGrantType, StringComparison.Ordinal))
        {
            return await HandleDeviceCodeGrantAsync(request, oauthService, userManager, jwtTokenService, dbContext, cancellationToken);
        }

        return Results.BadRequest(new { error = "unsupported_grant_type", error_description = "Only 'authorization_code', 'refresh_token', and '" + DeviceCodeGrantType + "' are supported." });
    }

    private static async Task<IResult> HandleAuthorizationCodeGrantAsync(
        TokenRequest request,
        IOAuthService oauthService,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Code) ||
            string.IsNullOrWhiteSpace(request.CodeVerifier) ||
            string.IsNullOrWhiteSpace(request.ClientId) ||
            string.IsNullOrWhiteSpace(request.RedirectUri))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "code, code_verifier, client_id, and redirect_uri are required." });
        }

        var authCode = oauthService.ValidateAndConsumeCode(request.Code, request.ClientId, request.RedirectUri, request.CodeVerifier);
        if (authCode is null)
        {
            return Results.BadRequest(new { error = InvalidGrant, error_description = "The authorization code is invalid, expired, or the PKCE verifier did not match." });
        }

        var user = await userManager.FindByIdAsync(authCode.UserId.ToString());
        if (user is null)
        {
            return Results.BadRequest(new { error = InvalidGrant, error_description = "User not found." });
        }

        var response = await MintOAuthTokensAsync(
            new OAuthTokenMintContext(
                user,
                authCode.ClientName,
                authCode.ClientId,
                authCode.Scope,
                oauthService,
                jwtTokenService,
                dbContext),
            cancellationToken);
        return Results.Ok(response);
    }

    private sealed record OAuthTokenMintContext(
        ApplicationUser User,
        string ClientName,
        string ClientId,
        string Scope,
        IOAuthService OAuthService,
        JwtTokenService JwtTokenService,
        ApplicationDbContext DbContext);

    private static async Task<OAuthTokenResponse> MintOAuthTokensAsync(
        OAuthTokenMintContext context,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var tokenLifetime = TimeSpan.FromDays(30);
        var mcpTokenEntity = new McpTokenEntity
        {
            Id = Guid.NewGuid(),
            UserId = context.User.Id,
            Label = $"{context.ClientName} (OAuth)",
            Scope = context.Scope,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(tokenLifetime)
        };

        context.DbContext.McpTokens.Add(mcpTokenEntity);
        await context.DbContext.SaveChangesAsync(cancellationToken);

        var jwt = context.JwtTokenService.CreateToken(context.User, tokenLifetime, mcpTokenEntity.Id, context.Scope);
        var newRefreshToken = context.OAuthService.CreateRefreshToken(mcpTokenEntity.Id, context.User.Id, context.ClientId, context.Scope, tokenLifetime);

        return new OAuthTokenResponse(
            AccessToken: jwt,
            TokenType: "Bearer",
            ExpiresIn: (int)tokenLifetime.TotalSeconds,
            RefreshToken: newRefreshToken,
            Scope: context.Scope);
    }

    private static async Task<IResult> HandleRefreshTokenGrantAsync(
        TokenRequest request,
        IOAuthService oauthService,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "refresh_token is required." });
        }

        var tokenLifetime = TimeSpan.FromDays(30);
        var rotated = oauthService.ValidateAndRotateRefreshToken(request.RefreshToken, request.ClientId ?? string.Empty, tokenLifetime);
        if (rotated is null)
        {
            return Results.BadRequest(new { error = InvalidGrant, error_description = "Refresh token is invalid or expired." });
        }

        var (existing, nextRefreshToken) = rotated.Value;
        var tokenRow = await dbContext.McpTokens.FindAsync([existing.TokenId], cancellationToken);
        if (tokenRow is null || tokenRow.RevokedAtUtc is not null)
        {
            oauthService.RevokeRefreshToken(nextRefreshToken);
            return Results.BadRequest(new { error = InvalidGrant, error_description = "Token has been revoked." });
        }

        var user = await userManager.FindByIdAsync(existing.UserId.ToString());
        if (user is null)
        {
            return Results.BadRequest(new { error = InvalidGrant, error_description = "User not found." });
        }

        var jwt = jwtTokenService.CreateToken(user, tokenLifetime, tokenRow.Id, existing.Scope);

        var response = new OAuthTokenResponse(
            AccessToken: jwt,
            TokenType: "Bearer",
            ExpiresIn: (int)tokenLifetime.TotalSeconds,
            RefreshToken: nextRefreshToken,
            Scope: existing.Scope);

        return Results.Ok(response);
    }

    private static async Task<IResult> HandleDeviceCodeGrantAsync(
        TokenRequest request,
        IOAuthService oauthService,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.DeviceCode) || string.IsNullOrWhiteSpace(request.ClientId))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "device_code and client_id are required." });
        }

        var outcome = oauthService.PollDeviceCode(request.DeviceCode, request.ClientId);
        return outcome switch
        {
            DevicePollOutcome.Pending => Results.BadRequest(new
            {
                error = "authorization_pending",
                error_description = "The user has not approved yet. Keep polling every 5 seconds."
            }),
            DevicePollOutcome.Denied => Results.BadRequest(new
            {
                error = "access_denied",
                error_description = "The user denied the authorization request."
            }),
            DevicePollOutcome.Approved approved => await MintDeviceTokensAsync(
                approved, userManager, oauthService, jwtTokenService, dbContext, cancellationToken),
            _ => Results.BadRequest(new
            {
                error = "expired_token",
                error_description = "The device code is invalid or expired. Start a new device authorization."
            }),
        };
    }

    private static async Task<IResult> MintDeviceTokensAsync(
        DevicePollOutcome.Approved approved,
        UserManager<ApplicationUser> userManager,
        IOAuthService oauthService,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByIdAsync(approved.UserId.ToString());
        if (user is null)
        {
            return Results.BadRequest(new { error = InvalidGrant, error_description = "User not found." });
        }

        var response = await MintOAuthTokensAsync(
            new OAuthTokenMintContext(
                user,
                approved.ClientName,
                approved.ClientId,
                approved.Scope,
                oauthService,
                jwtTokenService,
                dbContext),
            cancellationToken);
        return Results.Ok(response);
    }

    private static async Task<IResult> DeviceAuthorizeAsync(
        HttpContext context,
        IOAuthService oauthService,
        CancellationToken cancellationToken)
    {
        var (clientId, scopeRaw) = await ReadDeviceAuthorizeRequestAsync(context, cancellationToken);
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "client_id is required." });
        }

        var client = oauthService.GetClient(clientId);
        var clientName = client?.ClientName ?? clientId;
        var scope = McpTokenScopes.Normalize(string.IsNullOrWhiteSpace(scopeRaw) ? McpTokenScopes.Full : scopeRaw);
        var authorization = oauthService.CreateDeviceAuthorization(clientId, clientName, scope);

        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/');
        return Results.Ok(new
        {
            device_code = authorization.DeviceCode,
            user_code = authorization.UserCode,
            verification_uri = $"{baseUrl}/oauth/device",
            verification_uri_complete = $"{baseUrl}/oauth/device?code={Uri.EscapeDataString(authorization.UserCode)}",
            expires_in = (int)TimeSpan.FromMinutes(10).TotalSeconds,
            interval = 5
        });
    }

    private static async Task<(string ClientId, string? Scope)> ReadDeviceAuthorizeRequestAsync(
        HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(cancellationToken);
            return (form[ClientIdParam].ToString(), form[ScopeParam].ToString());
        }

        if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
            var root = doc.RootElement;
            return (
                root.TryGetProperty(ClientIdParam, out var ci) ? ci.GetString() ?? "" : "",
                root.TryGetProperty(ScopeParam, out var sc) ? sc.GetString() : null);
        }

        return ("", null);
    }

    private static async Task<IResult> DeviceGetAsync(
        HttpContext context,
        IOAuthService oauthService)
    {
        var code = context.Request.Query["code"].ToString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return Results.Content(DeviceEntryHtml, HtmlContentType);
        }

        var authorization = oauthService.FindDeviceAuthorizationByUserCode(code);
        if (authorization is null || DateTimeOffset.UtcNow > authorization.ExpiresAtUtc)
        {
            return Results.Content(
                RenderDeviceMessageHtml(Loc.System["Code expired"], Loc.System["This code is unknown or expired. Ask your terminal agent for a new one."]),
                HtmlContentType);
        }

        if (authorization.ApprovedUserId.HasValue || authorization.Denied)
        {
            return Results.Content(
                RenderDeviceMessageHtml("Already decided", "This code was already approved or denied. You can close this tab."),
                HtmlContentType);
        }

        var user = await EnsureAuthenticatedUserAsync(context);
        if (user?.Identity?.IsAuthenticated != true)
        {
            var returnUrl = context.Request.Path + context.Request.QueryString;
            return Results.LocalRedirect($"/auth/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        }

        var userName = user.Identity?.Name ?? "User";
        return Results.Content(
            RenderDeviceConsentHtml(authorization, userName),
            HtmlContentType);
    }

    private static async Task<IResult> DeviceApproveAsync(
        HttpContext context,
        IOAuthService oauthService)
    {
        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Form fields user_code and action are required." });
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var userCode = form["user_code"].ToString();
        var action = form["action"].ToString();

        var userIdClaim = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? context.User.FindFirst(AppClaims.Subject)?.Value;
        if (string.IsNullOrWhiteSpace(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }

        var approved = string.Equals(action, "approve", StringComparison.OrdinalIgnoreCase);
        if (!oauthService.ApproveDeviceAuthorization(userCode, userId, approved))
        {
            return Results.Content(
                RenderDeviceMessageHtml("Code expired", "This code is unknown or expired. Ask your terminal agent for a new one."),
                HtmlContentType);
        }

        return Results.Content(
            approved
                ? RenderDeviceMessageHtml(Loc.System["Approved"], Loc.System["Access granted. Return to your terminal: the agent picks up its token automatically."])
                : RenderDeviceMessageHtml(Loc.System["Denied"], Loc.System["Access denied. Your terminal agent was notified."]),
            HtmlContentType);
    }

    private static string DeviceEntryHtml =>
        $"""
        <!DOCTYPE html>
        <html lang="{AppCulture.CurrentLanguage}">
        <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1.0" />
        <title>{Loc.System["Connect device"]} - Habitinator</title></head>
        <body style="font-family:system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;">
        <div style="max-width:22rem;width:90%;text-align:center;">
        <h1>{Loc.System["Connect your terminal agent"]}</h1>
        <p>{Loc.System["Enter the code shown by your agent:"]}</p>
        <form method="get" action="/oauth/device">
        <input name="code" autocomplete="off" placeholder="XXXX-XXXX" style="font-size:1.5rem;text-align:center;width:100%;padding:0.5rem;" />
        <div style="margin-top:1rem;"><button type="submit" style="font-size:1rem;padding:0.6rem 1.5rem;">{Loc.System["Continue"]}</button></div>
        </form></div></body></html>
        """;

    private static string RenderDeviceConsentHtml(OAuthDeviceAuthorization authorization, string userName)
    {
        var encoder = HtmlEncoder.Default;
        var safeClient = encoder.Encode(authorization.ClientName);
        var safeUser = encoder.Encode(userName);
        var safeScope = encoder.Encode(authorization.Scope);
        var safeCode = encoder.Encode(authorization.UserCode);
        var scopeDesc = authorization.Scope switch
        {
            McpTokenScopes.TrackingOnly => Loc.System["Complete habits and dailies, track timer sessions, and read board summaries."],
            McpTokenScopes.ReadOnly => Loc.System["Read habits, dailies, todos, streaks, and board summaries."],
            _ => Loc.System["Full access to create, edit, reorder, track, and manage your boards."]
        };
        return $$"""
            <!DOCTYPE html>
            <html lang="{{AppCulture.CurrentLanguage}}">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>{{Loc.System[AuthorizeTitleKey, safeClient]}} - Habitinator</title></head>
            <body style="font-family:system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;">
            <div style="max-width:24rem;width:90%;text-align:center;">
            <h1>{{Loc.System[AuthorizeTitleKey, safeClient]}}</h1>
            <p>{{Loc.System["Signed in as <strong>{0}</strong>.", safeUser]}}</p>
            <p><strong>{{Loc.System["Scope: {0}", safeScope]}}</strong><br />{{scopeDesc}}</p>
            <form method="post" action="/oauth/device/approve">
            <input type="hidden" name="user_code" value="{{safeCode}}" />
            <button type="submit" name="action" value="deny" style="font-size:1rem;padding:0.6rem 1.2rem;">{{Loc.System["Deny"]}}</button>
            <button type="submit" name="action" value="approve" style="font-size:1rem;padding:0.6rem 1.2rem;">{{Loc.System["Allow Access"]}}</button>
            </form></div></body></html>
            """;
    }

    private static string RenderDeviceMessageHtml(string title, string body)
    {
        var encoder = HtmlEncoder.Default;
        return $"""
            <!DOCTYPE html>
            <html lang="{AppCulture.CurrentLanguage}">
            <head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>{encoder.Encode(title)} - Habitinator</title></head>
            <body style="font-family:system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;">
            <div style="max-width:24rem;width:90%;text-align:center;">
            <h1>{encoder.Encode(title)}</h1>
            <p>{encoder.Encode(body)}</p>
            </div></body></html>
            """;
    }

    private static async Task<IResult> RevokeAsync(
        HttpContext context,
        IOAuthService oauthService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        string? token = null;
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(cancellationToken);
            token = form["token"].ToString();
        }
        else if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("token", out var t))
            {
                token = t.GetString();
            }
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            oauthService.RevokeRefreshToken(token);

            // If it's a GUID matching an McpTokenEntity ID
            if (Guid.TryParse(token, out var tokenId))
            {
                var row = await dbContext.McpTokens.FindAsync([tokenId], cancellationToken);
                if (row is not null && row.RevokedAtUtc is null)
                {
                    row.RevokedAtUtc = DateTimeOffset.UtcNow;
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                oauthService.RevokeByTokenId(tokenId);
            }
        }

        return Results.Ok();
    }

    private static string RenderConsentHtml(
        string clientName,
        string clientId,
        string redirectUri,
        string scope,
        string? state,
        string codeChallenge,
        string userName)
    {
        var encoder = HtmlEncoder.Default;
        var safeClient = encoder.Encode(clientName);
        var safeUser = encoder.Encode(userName);
        var safeScope = encoder.Encode(scope);
        var safeRedirect = encoder.Encode(redirectUri);
        var safeClientId = encoder.Encode(clientId);
        var safeState = encoder.Encode(state ?? string.Empty);
        var safeChallenge = encoder.Encode(codeChallenge);

        var scopeDesc = scope switch
        {
            McpTokenScopes.TrackingOnly => Loc.System["Complete habits and dailies, track timer sessions, and read board summaries."],
            McpTokenScopes.ReadOnly => Loc.System["Read habits, dailies, todos, streaks, and board summaries."],
            _ => Loc.System["Full access to create, edit, reorder, track, and manage your boards."]
        };

        return $$"""
        <!DOCTYPE html>
        <html lang="{{AppCulture.CurrentLanguage}}">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1.0" />
            <title>{{Loc.System[AuthorizeTitleKey, safeClient]}} - Habitinator</title>
            <style>
                :root {
                    --bg: #0f172a;
                    --card-bg: #1e293b;
                    --text: #f8fafc;
                    --text-secondary: #94a3b8;
                    --primary: #3b82f6;
                    --primary-hover: #2563eb;
                    --border: #334155;
                    --btn-cancel: #475569;
                }
                @media (prefers-color-scheme: light) {
                    :root {
                        --bg: #f8fafc;
                        --card-bg: #ffffff;
                        --text: #0f172a;
                        --text-secondary: #64748b;
                        --primary: #2563eb;
                        --primary-hover: #1d4ed8;
                        --border: #e2e8f0;
                        --btn-cancel: #e2e8f0;
                    }
                }
                body {
                    margin: 0;
                    padding: 0;
                    min-height: 100vh;
                    background-color: var(--bg);
                    color: var(--text);
                    font-family: system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif;
                    display: flex;
                    align-items: center;
                    justify-content: center;
                }
                .card {
                    background-color: var(--card-bg);
                    border: 1px solid var(--border);
                    border-radius: 1rem;
                    padding: 2rem;
                    max-width: 26rem;
                    width: 90%;
                    box-shadow: 0 10px 25px -5px rgba(0, 0, 0, 0.2);
                }
                .header {
                    text-align: center;
                    margin-bottom: 1.5rem;
                }
                .badge {
                    display: inline-block;
                    padding: 0.25rem 0.75rem;
                    background: rgba(59, 130, 246, 0.15);
                    color: var(--primary);
                    border-radius: 6px;
                    font-size: 0.8125rem;
                    font-weight: 600;
                    margin-bottom: 0.75rem;
                }
                h1 {
                    font-size: 1.35rem;
                    margin: 0 0 0.5rem 0;
                }
                p {
                    color: var(--text-secondary);
                    font-size: 0.9375rem;
                    line-height: 1.45;
                    margin: 0 0 1.25rem 0;
                }
                .permissions {
                    background: rgba(0, 0, 0, 0.05);
                    border: 1px solid var(--border);
                    border-radius: 0.5rem;
                    padding: 1rem;
                    margin-bottom: 1.5rem;
                    font-size: 0.875rem;
                }
                .permissions strong {
                    color: var(--text);
                    display: block;
                    margin-bottom: 0.25rem;
                }
                .actions {
                    display: flex;
                    gap: 0.75rem;
                }
                button {
                    flex: 1;
                    padding: 0.75rem 1rem;
                    font-size: 0.9375rem;
                    font-weight: 600;
                    border-radius: 0.5rem;
                    border: none;
                    cursor: pointer;
                    transition: background 0.15s ease;
                }
                .btn-primary {
                    background-color: var(--primary);
                    color: #ffffff;
                }
                .btn-primary:hover {
                    background-color: var(--primary-hover);
                }
                .btn-cancel {
                    background-color: transparent;
                    color: var(--text-secondary);
                    border: 1px solid var(--border);
                }
                .btn-cancel:hover {
                    background-color: rgba(0, 0, 0, 0.05);
                }
            </style>
        </head>
        <body>
            <div class="card">
                <div class="header">
                    <span class="badge">{{Loc.System["Habitinator AI Access"]}}</span>
                    <h1>{{Loc.System[AuthorizeTitleKey, safeClient]}}</h1>
                    <p>{{Loc.System["Signed in as <strong>{0}</strong>.", safeUser]}}</p>
                </div>
                <div class="permissions">
                    <strong>{{Loc.System["Requested Scope: {0}", safeScope]}}</strong>
                    <div>{{scopeDesc}}</div>
                </div>
                <form method="post" action="/oauth/authorize">
                    <input type="hidden" name="client_id" value="{{safeClientId}}" />
                    <input type="hidden" name="redirect_uri" value="{{safeRedirect}}" />
                    <input type="hidden" name=ScopeParam value="{{safeScope}}" />
                    <input type="hidden" name="state" value="{{safeState}}" />
                    <input type="hidden" name="code_challenge" value="{{safeChallenge}}" />
                    <div class="actions">
                        <button type="submit" name="action" value="deny" class="btn-cancel">{{Loc.System["Deny"]}}</button>
                        <button type="submit" name="action" value="approve" class="btn-primary">{{Loc.System["Allow Access"]}}</button>
                    </div>
                </form>
            </div>
        </body>
        </html>
        """;
    }
}
