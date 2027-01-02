using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.WebUtilities;

namespace App.Web.Auth;

public sealed class OAuthService
{
    internal const string AuthMethodClientSecretPost = "client_secret_post";
    internal const string AuthMethodClientSecretBasic = "client_secret_basic";
    private const string ClientClaude = "claude";
    private const string ClientCursor = "cursor";
    private const string ClientVsCode = "vscode";
    private static readonly TimeSpan DefaultCodeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DeviceCodeLifetime = TimeSpan.FromMinutes(10);
    private const string UserCodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private readonly ConcurrentDictionary<string, OAuthClient> _clients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OAuthAuthorizationCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OAuthRefreshToken> _refreshTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OAuthDeviceAuthorization> _deviceAuthorizations = new(StringComparer.Ordinal);

    public OAuthClient RegisterClient(OAuthClientRegistrationRequest request, string? clientSecret = null)
    {
        var clientId = "client_" + Guid.NewGuid().ToString("N");
        var clientName = string.IsNullOrWhiteSpace(request.ClientName) ? "External AI Assistant" : request.ClientName.Trim();
        var redirectUris = request.RedirectUris?.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).ToList()
            ?? (IReadOnlyList<string>)[];

        var authMethod = request.TokenEndpointAuthMethod?.Trim().ToLowerInvariant() switch
        {
            AuthMethodClientSecretPost => AuthMethodClientSecretPost,
            AuthMethodClientSecretBasic => AuthMethodClientSecretBasic,
            _ => "none"
        };

        var secretHash = authMethod is AuthMethodClientSecretPost or AuthMethodClientSecretBasic && !string.IsNullOrWhiteSpace(clientSecret)
            ? HashSecret(clientSecret)
            : null;
        var client = new OAuthClient(
            ClientId: clientId,
            ClientName: clientName,
            RedirectUris: redirectUris,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            TokenEndpointAuthMethod: authMethod,
            ClientSecretHash: secretHash);

        _clients[clientId] = client;
        return client;
    }

    public OAuthClient? GetClient(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return null;
        }

        if (_clients.TryGetValue(clientId, out var client))
        {
            return client;
        }

        // Allow known default desktop/CLI client identifiers without prior registration
        return new OAuthClient(
            ClientId: clientId,
            ClientName: ResolveWellKnownClientName(clientId),
            RedirectUris: [],
            CreatedAtUtc: DateTimeOffset.UtcNow);
    }

    public static bool ValidateRedirectUri(OAuthClient? client, string redirectUri)
    {
        if (client is null || string.IsNullOrWhiteSpace(redirectUri))
        {
            return false;
        }

        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri))
        {
            return false;
        }

        // Registered clients must use one of the redirect URIs they registered.
        if (client.RedirectUris.Count > 0)
        {
            return client.RedirectUris.Any(u => string.Equals(u, redirectUri, StringComparison.OrdinalIgnoreCase));
        }

        // Unregistered well-known clients get only narrowly scoped built-in redirect rules.
        var clientId = client.ClientId.ToLowerInvariant();
        if (IsWellKnownNativeClient(clientId))
        {
            if (uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return true;
            }

            return IsAllowedCustomScheme(clientId, uri.Scheme);
        }

        if (clientId is "google-gemini" or "gemini-online")
        {
            return uri.Scheme == Uri.UriSchemeHttps
                   && string.Equals(uri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(uri.AbsolutePath, "/oauth/callback", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static bool VerifyClientSecret(OAuthClient? client, string? clientSecret)
    {
        if (client is null)
        {
            return false;
        }

        if (client.TokenEndpointAuthMethod is not (AuthMethodClientSecretPost or AuthMethodClientSecretBasic))
        {
            return true;
        }

        if (string.IsNullOrEmpty(client.ClientSecretHash) || string.IsNullOrEmpty(clientSecret))
        {
            return false;
        }

        var provided = Encoding.UTF8.GetBytes(HashSecret(clientSecret));
        var expected = Encoding.UTF8.GetBytes(client.ClientSecretHash);
        return CryptographicOperations.FixedTimeEquals(provided, expected);
    }

    private static bool IsWellKnownNativeClient(string clientId) =>
        clientId is ClientClaude or "claude-desktop" or ClientCursor or ClientVsCode or "opencode" or "hermes" or "antigravity";

    private static bool IsAllowedCustomScheme(string clientId, string scheme) => clientId switch
    {
        ClientClaude or "claude-desktop" => string.Equals(scheme, ClientClaude, StringComparison.OrdinalIgnoreCase),
        ClientCursor => string.Equals(scheme, ClientCursor, StringComparison.OrdinalIgnoreCase),
        ClientVsCode => string.Equals(scheme, ClientVsCode, StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static string HashSecret(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public string CreateAuthorizationCode(Guid userId, string clientId, string clientName, string redirectUri, string scope, string codeChallenge)
    {
        var code = "code_" + Guid.NewGuid().ToString("N") + RandomNumberGenerator.GetHexString(16);
        var authCode = new OAuthAuthorizationCode(
            Code: code,
            UserId: userId,
            ClientId: clientId,
            ClientName: clientName,
            RedirectUri: redirectUri,
            Scope: scope,
            CodeChallenge: codeChallenge,
            ExpiresAtUtc: DateTimeOffset.UtcNow.Add(DefaultCodeLifetime));

        _codes[code] = authCode;
        return code;
    }

    public OAuthAuthorizationCode? ValidateAndConsumeCode(string code, string clientId, string redirectUri, string codeVerifier)
    {
        if (string.IsNullOrWhiteSpace(code) || !_codes.TryRemove(code, out var authCode))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow > authCode.ExpiresAtUtc)
        {
            return null;
        }

        if (!string.Equals(authCode.ClientId, clientId, StringComparison.Ordinal))
        {
            return null;
        }

        if (!string.Equals(authCode.RedirectUri, redirectUri, StringComparison.Ordinal))
        {
            return null;
        }

        if (!VerifyPkce(codeVerifier, authCode.CodeChallenge))
        {
            return null;
        }

        return authCode;
    }

    public string CreateRefreshToken(Guid tokenId, Guid userId, string clientId, string scope, TimeSpan lifetime)
    {
        var token = "rt_" + Guid.NewGuid().ToString("N") + RandomNumberGenerator.GetHexString(24);
        var refreshToken = new OAuthRefreshToken(
            Token: token,
            TokenId: tokenId,
            UserId: userId,
            ClientId: clientId,
            Scope: scope,
            ExpiresAtUtc: DateTimeOffset.UtcNow.Add(lifetime));

        _refreshTokens[token] = refreshToken;
        return token;
    }

    public (OAuthRefreshToken TokenInfo, string NewRefreshToken)? ValidateAndRotateRefreshToken(string refreshToken, string clientId, TimeSpan lifetime)
    {
        if (string.IsNullOrWhiteSpace(refreshToken) || !_refreshTokens.TryRemove(refreshToken, out var existing))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow > existing.ExpiresAtUtc)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(clientId) && !string.Equals(existing.ClientId, clientId, StringComparison.Ordinal))
        {
            return null;
        }

        var newRefreshToken = CreateRefreshToken(existing.TokenId, existing.UserId, existing.ClientId, existing.Scope, lifetime);
        return (existing, newRefreshToken);
    }

    public void RevokeRefreshToken(string refreshToken)
    {
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            _refreshTokens.TryRemove(refreshToken, out _);
        }
    }

    public void RevokeByTokenId(Guid tokenId)
    {
        var matches = _refreshTokens.Where(kvp => kvp.Value.TokenId == tokenId).Select(kvp => kvp.Key).ToList();
        foreach (var key in matches)
        {
            _refreshTokens.TryRemove(key, out _);
        }
    }

    /// <summary>Starts an RFC 8628 device authorization.</summary>
    public OAuthDeviceAuthorization CreateDeviceAuthorization(string clientId, string clientName, string scope)
    {
        var deviceCode = "dev_" + Guid.NewGuid().ToString("N") + RandomNumberGenerator.GetHexString(16);
        string userCode;
        do
        {
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = UserCodeAlphabet[RandomNumberGenerator.GetInt32(UserCodeAlphabet.Length)];
            }

            userCode = new string(chars, 0, 4) + "-" + new string(chars, 4, 4);
        }
        while (_deviceAuthorizations.Values.Any(d => string.Equals(d.UserCode, userCode, StringComparison.Ordinal)));

        var authorization = new OAuthDeviceAuthorization(
            DeviceCode: deviceCode,
            UserCode: userCode,
            ClientId: clientId,
            ClientName: clientName,
            Scope: scope,
            ExpiresAtUtc: DateTimeOffset.UtcNow.Add(DeviceCodeLifetime),
            ApprovedUserId: null,
            Denied: false);
        _deviceAuthorizations[deviceCode] = authorization;
        return authorization;
    }

    public OAuthDeviceAuthorization? FindDeviceAuthorizationByUserCode(string userCode)
    {
        var normalized = NormalizeUserCode(userCode);
        return _deviceAuthorizations.Values.FirstOrDefault(d =>
            string.Equals(NormalizeUserCode(d.UserCode), normalized, StringComparison.Ordinal));
    }

    public bool ApproveDeviceAuthorization(string userCode, Guid userId, bool approved)
    {
        var existing = FindDeviceAuthorizationByUserCode(userCode);
        if (existing is null || DateTimeOffset.UtcNow > existing.ExpiresAtUtc)
        {
            return false;
        }

        _deviceAuthorizations[existing.DeviceCode] = approved
            ? existing with { ApprovedUserId = userId }
            : existing with { Denied = true };
        return true;
    }

    public DevicePollOutcome PollDeviceCode(string deviceCode, string clientId)
    {
        if (string.IsNullOrWhiteSpace(deviceCode) || !_deviceAuthorizations.TryGetValue(deviceCode, out var existing))
        {
            return new DevicePollOutcome.Expired();
        }

        if (!string.IsNullOrWhiteSpace(clientId) && !string.Equals(existing.ClientId, clientId, StringComparison.Ordinal))
        {
            return new DevicePollOutcome.Expired();
        }

        if (DateTimeOffset.UtcNow > existing.ExpiresAtUtc)
        {
            _deviceAuthorizations.TryRemove(deviceCode, out _);
            return new DevicePollOutcome.Expired();
        }

        if (existing.Denied)
        {
            _deviceAuthorizations.TryRemove(deviceCode, out _);
            return new DevicePollOutcome.Denied();
        }

        if (existing.ApprovedUserId is { } userId)
        {
            _deviceAuthorizations.TryRemove(deviceCode, out _);
            return new DevicePollOutcome.Approved(userId, existing.Scope, existing.ClientId, existing.ClientName);
        }

        return new DevicePollOutcome.Pending();
    }

    public static string NormalizeUserCode(string userCode) =>
        new((userCode ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static bool VerifyPkce(string codeVerifier, string codeChallenge)
    {
        if (string.IsNullOrEmpty(codeVerifier) || string.IsNullOrEmpty(codeChallenge))
        {
            return false;
        }

        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        var computed = WebEncoders.Base64UrlEncode(hash);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computed),
            Encoding.UTF8.GetBytes(codeChallenge));
    }

    private static string ResolveWellKnownClientName(string clientId)
    {
        return clientId.ToLowerInvariant() switch
        {
            "claude" or "claude-desktop" => "Claude Desktop",
            "cursor" => "Cursor",
            "vscode" => "VS Code",
            "opencode" => "OpenCode",
            "hermes" => "Hermes",
            "antigravity" => "Antigravity",
            "google-gemini" or "gemini-online" => "Gemini",
            _ => clientId
        };
    }
}
