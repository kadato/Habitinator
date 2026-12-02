using System.Security.Cryptography;
using System.Text.Json;

using App.Shared.RCL.Services;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace App.Web.Services;

/// <summary>
///     Signs the pending item list for an assistant bulk archive. The token is a confirmation,
///     not an authorization: the assistant tool creates it, the drawer shows a button, and only
///     the confirm endpoint redeems it. Data Protection keeps the item ids and the user id
///     tamper-proof, so the client cannot widen the set.
/// </summary>
public sealed class BulkArchiveConfirmationService(
    IDataProtectionProvider dataProtectionProvider,
    IClock clock)
{
    public const int MaxItemIds = 50;

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly IDataProtector _protector =
        dataProtectionProvider.CreateProtector("Habitinator.AiBulkArchiveConfirmation.v1");

    public string CreateToken(Guid userId, IReadOnlyList<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        var ids = itemIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(MaxItemIds)
            .ToArray();
        var payload = new Payload(userId, ids, clock.UtcNow.Add(Lifetime).ToUnixTimeSeconds());
        return WebEncoders.Base64UrlEncode(_protector.Protect(JsonSerializer.SerializeToUtf8Bytes(payload)));
    }

    public bool TryResolve(string? token, Guid userId, out IReadOnlyList<Guid> itemIds)
    {
        itemIds = [];
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        try
        {
            var json = _protector.Unprotect(WebEncoders.Base64UrlDecode(token.Trim()));
            var payload = JsonSerializer.Deserialize<Payload>(json);
            if (payload is null
                || payload.UserId != userId
                || payload.ExpiresAtUnixSeconds < clock.UtcNow.ToUnixTimeSeconds())
            {
                return false;
            }

            var ids = payload.ItemIds?
                .Where(id => id != Guid.Empty)
                .Distinct()
                .Take(MaxItemIds)
                .ToArray() ?? [];
            if (ids.Length == 0)
            {
                return false;
            }

            itemIds = ids;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException or ArgumentException)
        {
            return false;
        }
    }

    private sealed record Payload(Guid UserId, Guid[]? ItemIds, long ExpiresAtUnixSeconds);
}
