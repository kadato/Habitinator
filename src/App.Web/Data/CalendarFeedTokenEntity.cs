namespace App.Web.Data;

/// <summary>
///     One calendar feed token per user. Only the SHA-256 hash of the token is stored, so the
///     full URL is shown once when the token is created or rotated.
/// </summary>
public sealed class CalendarFeedTokenEntity
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public ApplicationUser? User { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? LastUsedAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }
}
