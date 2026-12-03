using App.Shared.RCL.Services.Board.Local;

namespace App.MAUI.Services;

public sealed class MauiCurrentUserKeyProvider(IAuthTokenStore tokens) : ICurrentUserKeyProvider
{
    private sealed record CachedKey(string? Token, string? Key);

    // The board reads the user key after every tap, so cache the decoded JWT instead of
    // decoding and parsing its payload again.
    private volatile CachedKey? _cached;

    public async Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default)
    {
        // The access token carries the email, so the common signed-in path needs one
        // encrypted read. The stored copy is only a fallback for tokens without the claim.
        var jwt = await tokens.GetAccessTokenAsync(cancellationToken);
        if (_cached is { } cached && string.Equals(cached.Token, jwt, StringComparison.Ordinal))
        {
            return cached.Key;
        }

        var fromJwt = JwtAccessTokenDisplayClaims.TryGetEmail(jwt);
        var email = !string.IsNullOrWhiteSpace(fromJwt)
            ? fromJwt
            : await tokens.GetEmailAsync(cancellationToken);
        var key = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToUpperInvariant();
        _cached = new CachedKey(jwt, key);
        return key;
    }

    public async Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrEmpty(await tokens.GetAccessTokenAsync(cancellationToken));
}
