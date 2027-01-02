using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Web.Data;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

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
    private const string StateParam = "state";
    private const string McpPublicCorsPolicy = "McpPublic";
    private const string HtmlContentType = "text/html; charset=utf-8";

    private static readonly string[] ResponseTypesSupported = ["code"];
    private static readonly string[] GrantTypesSupported = ["authorization_code", RefreshTokenParam, DeviceCodeGrantType];
    private static readonly string[] CodeChallengeMethodsSupported = ["S256"];
    private static readonly string[] TokenEndpointAuthMethodsSupported = ["none", OAuthService.AuthMethodClientSecretPost, OAuthService.AuthMethodClientSecretBasic];
    private static readonly string[] BearerMethodsSupported = ["header"];
    private static readonly string[] ScopesSupported = [McpTokenScopes.Full, McpTokenScopes.TrackingOnly, McpTokenScopes.ReadOnly];

    public static void MapOAuthRoutes(this IEndpointRouteBuilder endpoints)
    {
        // RFC 9728 Protected Resource Metadata
        endpoints.MapGet("/.well-known/oauth-protected-resource", GetProtectedResourceMetadata)
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        endpoints.MapGet("/.well-known/oauth-protected-resource/mcp", GetProtectedResourceMetadata)
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        // RFC 8414 Authorization Server Metadata
        endpoints.MapGet("/.well-known/oauth-authorization-server", GetAuthorizationServerMetadata)
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        endpoints.MapGet("/.well-known/openid-configuration", GetAuthorizationServerMetadata)
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("api");

        // RFC 7591 Dynamic Client Registration
        endpoints.MapPost("/oauth/register", RegisterClientAsync)
            .RequireCors(McpPublicCorsPolicy)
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
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");

        // RFC 8628 Device Authorization Grant (headless agents: no pasted secrets)
        endpoints.MapPost("/oauth/device/authorize", DeviceAuthorizeAsync)
            .RequireCors(McpPublicCorsPolicy)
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
            .RequireCors(McpPublicCorsPolicy)
            .AllowAnonymous()
            .DisableAntiforgery()
            .RequireRateLimiting("auth");
    }

    internal static string ResolveBaseUrl(HttpContext context, SitePublicOptions site, IHostEnvironment environment) =>
        environment.IsDevelopment()
            ? $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/')
            : site.PublicBaseUrl.OriginalString.TrimEnd('/');

    private static IResult GetProtectedResourceMetadata(
        HttpContext context,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment)
    {
        var baseUrl = ResolveBaseUrl(context, site.Value, environment);
        return Results.Ok(new Dictionary<string, object?>
        {
            ["resource"] = $"{baseUrl}/mcp",
            ["authorization_servers"] = new[] { baseUrl },
            ["bearer_methods_supported"] = BearerMethodsSupported,
            ["scopes_supported"] = ScopesSupported
        });
    }

    private static IResult GetAuthorizationServerMetadata(
        HttpContext context,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment)
    {
        var baseUrl = ResolveBaseUrl(context, site.Value, environment);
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
        OAuthService oauthService)
    {
        var authMethod = request.TokenEndpointAuthMethod?.Trim().ToLowerInvariant() switch
        {
            OAuthService.AuthMethodClientSecretPost => OAuthService.AuthMethodClientSecretPost,
            OAuthService.AuthMethodClientSecretBasic => OAuthService.AuthMethodClientSecretBasic,
            _ => "none"
        };
        var clientSecret = authMethod is OAuthService.AuthMethodClientSecretPost or OAuthService.AuthMethodClientSecretBasic
            ? "cs_" + RandomNumberGenerator.GetHexString(32)
            : null;
        var client = oauthService.RegisterClient(request, clientSecret);
        var response = new OAuthClientRegistrationResponse(
            ClientId: client.ClientId,
            ClientName: client.ClientName,
            RedirectUris: client.RedirectUris,
            GrantTypes: GrantTypesSupported,
            ResponseTypes: ResponseTypesSupported,
            TokenEndpointAuthMethod: client.TokenEndpointAuthMethod,
            ClientSecret: clientSecret);

        return Results.Json(response, statusCode: (int)HttpStatusCode.Created);
    }

    private static async Task<IResult> AuthorizeGetAsync(
        HttpContext context,
        OAuthService oauthService)
    {
        var responseType = context.Request.Query["response_type"].ToString();
        var clientId = context.Request.Query[ClientIdParam].ToString();
        var redirectUri = context.Request.Query[RedirectUriParam].ToString();
        var scope = context.Request.Query[ScopeParam].ToString();
        var state = context.Request.Query[StateParam].ToString();
        var codeChallenge = context.Request.Query["code_challenge"].ToString();
        var codeChallengeMethod = context.Request.Query["code_challenge_method"].ToString();

        var client = oauthService.GetClient(clientId);
        var validationError = ValidateAuthorizeRequest(client, responseType, redirectUri, codeChallenge, codeChallengeMethod);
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
        var returnUrlForSwitch = context.Request.Path + context.Request.QueryString;
        var switchAccountUrl = $"/auth/login?returnUrl={Uri.EscapeDataString(returnUrlForSwitch)}";

        var html = OAuthHtmlTemplates.RenderConsentHtml(
            clientName: clientName,
            clientId: clientId,
            redirectUri: redirectUri,
            scope: normalizedScope,
            state: state,
            codeChallenge: codeChallenge,
            userName: userName,
            switchAccountUrl: switchAccountUrl);

        return Results.Content(html, HtmlContentType);
    }

    private static IResult? ValidateAuthorizeRequest(
        OAuthClient? client,
        string responseType,
        string redirectUri,
        string codeChallenge,
        string codeChallengeMethod)
    {
        if (string.IsNullOrWhiteSpace(redirectUri) || !OAuthService.ValidateRedirectUri(client, redirectUri))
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

    private static async Task<IResult> AuthorizePostAsync(
        HttpContext context,
        OAuthService oauthService)
    {
        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Form fields action, client_id, redirect_uri, and code_challenge are required." });
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var action = form["action"].ToString();
        var clientId = form[ClientIdParam].ToString();
        var redirectUri = form[RedirectUriParam].ToString();
        var scope = form[ScopeParam].ToString();
        var state = form[StateParam].ToString();
        var codeChallenge = form["code_challenge"].ToString();
        var codeChallengeMethod = form["code_challenge_method"].ToString();

        var client = oauthService.GetClient(clientId);
        if (string.IsNullOrWhiteSpace(redirectUri) || !OAuthService.ValidateRedirectUri(client, redirectUri))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Invalid redirect_uri." });
        }

        if (action == "deny")
        {
            var denyParams = new Dictionary<string, string?>
            {
                ["error"] = "access_denied",
                ["error_description"] = "The user denied the authorization request."
            };
            if (!string.IsNullOrWhiteSpace(state))
            {
                denyParams[StateParam] = state;
            }
            return Results.Redirect(QueryHelpers.AddQueryString(redirectUri, denyParams));
        }

        if (!string.Equals(action, "approve", StringComparison.OrdinalIgnoreCase))
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "action must be approve or deny." });
        }

        if (string.IsNullOrWhiteSpace(codeChallengeMethod))
        {
            codeChallengeMethod = "S256";
        }

        var validationError = ValidateAuthorizeRequest(client, "code", redirectUri, codeChallenge, codeChallengeMethod);
        if (validationError is not null)
        {
            return validationError;
        }

        if (AuthenticatedUserId.TryGet(context.User) is not { } userId)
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

        var targetParams = new Dictionary<string, string?> { ["code"] = code };
        if (!string.IsNullOrWhiteSpace(state))
        {
            targetParams[StateParam] = state;
        }

        return Results.Redirect(QueryHelpers.AddQueryString(redirectUri, targetParams));
    }

    private sealed record TokenRequest(
        string? GrantType,
        string? Code,
        string? RedirectUri,
        string? ClientId,
        string? CodeVerifier,
        string? RefreshToken,
        string? DeviceCode,
        string? ClientSecret = null);

    private static async Task<TokenRequest> ReadTokenRequestAsync(HttpContext context, CancellationToken cancellationToken)
    {
        TokenRequest parsed;
        if (context.Request.HasFormContentType)
        {
            parsed = await ReadTokenRequestFromFormAsync(context, cancellationToken);
        }
        else if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            parsed = await ReadTokenRequestFromJsonAsync(context, cancellationToken);
        }
        else
        {
            parsed = new TokenRequest(null, null, null, null, null, null, null);
        }

        if (TryReadBasicClientCredentials(
                context.Request.Headers.Authorization.ToString(),
                out var basicClientId,
                out var basicClientSecret))
        {
            parsed = parsed with
            {
                ClientId = string.IsNullOrWhiteSpace(parsed.ClientId) ? basicClientId : parsed.ClientId,
                ClientSecret = string.IsNullOrWhiteSpace(parsed.ClientSecret) ? basicClientSecret : parsed.ClientSecret
            };
        }

        return parsed;
    }

    private static bool TryReadBasicClientCredentials(string? authorizationHeader, out string clientId, out string clientSecret)
    {
        clientId = string.Empty;
        clientSecret = string.Empty;
        if (string.IsNullOrWhiteSpace(authorizationHeader)
            || !authorizationHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var encoded = authorizationHeader["Basic ".Length..].Trim();
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var colon = decoded.IndexOf(':');
            var rawId = colon >= 0 ? decoded[..colon] : decoded;
            var rawSecret = colon >= 0 ? decoded[(colon + 1)..] : string.Empty;
            var unescapedId = Uri.UnescapeDataString(rawId.Replace("+", "%20", StringComparison.Ordinal));
            var unescapedSecret = Uri.UnescapeDataString(rawSecret.Replace("+", "%20", StringComparison.Ordinal));
            if (string.IsNullOrWhiteSpace(unescapedId))
            {
                return false;
            }

            clientId = unescapedId;
            clientSecret = unescapedSecret;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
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
            DeviceCode: form["device_code"].ToString(),
            ClientSecret: form["client_secret"].ToString());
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
            DeviceCode: ReadString(root, "device_code"),
            ClientSecret: ReadString(root, "client_secret"));
    }

    private static string? ReadString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var value) ? value.GetString() : null;

    private static async Task<IResult> TokenAsync(
        HttpContext context,
        OAuthService oauthService,
        UserManager<ApplicationUser> userManager,
        JwtTokenService jwtTokenService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var request = await ReadTokenRequestAsync(context, cancellationToken);

        if (string.IsNullOrWhiteSpace(request.ClientId)
            || !OAuthService.VerifyClientSecret(oauthService.GetClient(request.ClientId), request.ClientSecret))
        {
            return Results.Json(
                new { error = "invalid_client", error_description = "Client authentication failed." },
                statusCode: (int)HttpStatusCode.Unauthorized);
        }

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
        OAuthService oauthService,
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
        OAuthService OAuthService,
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
        OAuthService oauthService,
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
        OAuthService oauthService,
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
        OAuthService oauthService,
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
        OAuthService oauthService,
        IOptions<SitePublicOptions> site,
        IWebHostEnvironment environment,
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

        var baseUrl = ResolveBaseUrl(context, site.Value, environment);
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
        OAuthService oauthService)
    {
        var code = context.Request.Query["code"].ToString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return Results.Content(OAuthHtmlTemplates.DeviceEntryHtml(), HtmlContentType);
        }

        var authorization = oauthService.FindDeviceAuthorizationByUserCode(code);
        if (authorization is null || DateTimeOffset.UtcNow > authorization.ExpiresAtUtc)
        {
            return Results.Content(
                OAuthHtmlTemplates.RenderDeviceMessageHtml(Loc.System["Code expired"], Loc.System["This code is unknown or expired. Ask your terminal agent for a new one."]),
                HtmlContentType);
        }

        if (authorization.ApprovedUserId.HasValue || authorization.Denied)
        {
            return Results.Content(
                OAuthHtmlTemplates.RenderDeviceMessageHtml("Already decided", "This code was already approved or denied. You can close this tab."),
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
            OAuthHtmlTemplates.RenderDeviceConsentHtml(authorization, userName),
            HtmlContentType);
    }

    private static async Task<IResult> DeviceApproveAsync(
        HttpContext context,
        OAuthService oauthService)
    {
        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest(new { error = InvalidRequest, error_description = "Form fields user_code and action are required." });
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var userCode = form["user_code"].ToString();
        var action = form["action"].ToString();

        if (AuthenticatedUserId.TryGet(context.User) is not { } userId)
        {
            return Results.Unauthorized();
        }

        var approved = string.Equals(action, "approve", StringComparison.OrdinalIgnoreCase);
        if (!oauthService.ApproveDeviceAuthorization(userCode, userId, approved))
        {
            return Results.Content(
                OAuthHtmlTemplates.RenderDeviceMessageHtml(Loc.System["Code expired"], Loc.System["This code is unknown or expired. Ask your terminal agent for a new one."]),
                HtmlContentType);
        }

        return Results.Content(
            approved
                ? OAuthHtmlTemplates.RenderDeviceMessageHtml(Loc.System["Approved"], Loc.System["Access granted. Return to your terminal: the agent picks up its token automatically."])
                : OAuthHtmlTemplates.RenderDeviceMessageHtml(Loc.System["Denied"], Loc.System["Access denied. Your terminal agent was notified."]),
            HtmlContentType);
    }

    private static async Task<IResult> RevokeAsync(
        HttpContext context,
        OAuthService oauthService,
        ApplicationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        var token = await ReadRevokeTokenAsync(context, cancellationToken);
        if (!string.IsNullOrWhiteSpace(token))
        {
            oauthService.RevokeRefreshToken(token);
            await RevokeOwnedTokenByIdAsync(context, oauthService, dbContext, token, cancellationToken);
        }

        return Results.Ok();
    }

    private static async Task<string?> ReadRevokeTokenAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(cancellationToken);
            return form["token"].ToString();
        }

        if (context.Request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("token", out var t))
            {
                return t.GetString();
            }
        }

        return null;
    }

    private static async Task RevokeOwnedTokenByIdAsync(
        HttpContext context,
        OAuthService oauthService,
        ApplicationDbContext dbContext,
        string token,
        CancellationToken cancellationToken)
    {
        // A raw token id may only revoke a registry row owned by the signed-in user.
        if (!Guid.TryParse(token, out var tokenId))
        {
            return;
        }

        var user = await EnsureAuthenticatedUserAsync(context);
        if (AuthenticatedUserId.TryGet(user) is not { } userId)
        {
            return;
        }

        var row = await dbContext.McpTokens.FindAsync([tokenId], cancellationToken);
        if (row is null || row.UserId != userId)
        {
            return;
        }

        if (row.RevokedAtUtc is null)
        {
            row.RevokedAtUtc = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        oauthService.RevokeByTokenId(tokenId);
    }
}
