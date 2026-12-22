using System.Security.Cryptography;
using System.Text;

using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed record CalendarFeedStatus(
    bool HasActiveToken,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

public sealed record CalendarFeedToken(string Token, CalendarFeedStatus Status);

public interface ICalendarFeedService
{
    Task<CalendarFeedStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Creates a feed token, or replaces the existing one. The raw token is returned once.</summary>
    Task<CalendarFeedToken> CreateAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<bool> RevokeAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Maps a raw feed token to its user. Returns null for a missing, revoked, or malformed token.</summary>
    Task<Guid?> ResolveUserIdAsync(string token, CancellationToken cancellationToken = default);
}

public sealed class CalendarFeedService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    CalendarFeedCache? feedCache = null) : ICalendarFeedService
{
    private static readonly TimeSpan LastUsedWriteInterval = TimeSpan.FromHours(1);

    public async Task<CalendarFeedStatus> GetStatusAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.CalendarFeedTokens.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        return ToStatus(row);
    }

    public async Task<CalendarFeedToken> CreateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var token = NewToken();
        var hash = HashToken(token);
        var now = DateTimeOffset.UtcNow;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.CalendarFeedTokens.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (row is null)
        {
            row = new CalendarFeedTokenEntity { Id = Guid.NewGuid(), UserId = userId };
            db.CalendarFeedTokens.Add(row);
        }

        row.TokenHash = hash;
        row.CreatedAtUtc = now;
        row.LastUsedAtUtc = null;
        row.RevokedAtUtc = null;
        await db.SaveChangesAsync(cancellationToken);
        feedCache?.InvalidateUser(userId);

        return new CalendarFeedToken(token, new CalendarFeedStatus(true, now, null));
    }

    public async Task<bool> RevokeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.CalendarFeedTokens.FirstOrDefaultAsync(x => x.UserId == userId, cancellationToken);
        if (row is null || row.RevokedAtUtc is not null)
        {
            return false;
        }

        row.RevokedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        feedCache?.InvalidateUser(userId);
        return true;
    }

    public async Task<Guid?> ResolveUserIdAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!IsValidTokenFormat(token))
        {
            return null;
        }

        var hash = HashToken(token);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.CalendarFeedTokens
            .FirstOrDefaultAsync(x => x.TokenHash == hash && x.RevokedAtUtc == null, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        if (row.LastUsedAtUtc is null || now - row.LastUsedAtUtc.Value >= LastUsedWriteInterval)
        {
            row.LastUsedAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
        }

        return row.UserId;
    }

    private static CalendarFeedStatus ToStatus(CalendarFeedTokenEntity? row) =>
        row is null || row.RevokedAtUtc is not null
            ? new CalendarFeedStatus(false, null, null)
            : new CalendarFeedStatus(true, row.CreatedAtUtc, row.LastUsedAtUtc);

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    internal static bool IsValidTokenFormat(string? token) =>
        !string.IsNullOrWhiteSpace(token) && token.Length is >= 32 and <= 128;

    internal static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
