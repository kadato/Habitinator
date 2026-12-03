using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

/// <summary>Builds the personal data export payload for a user.</summary>
public sealed class UserDataExportService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IUserTimeZoneService timeZone)
{
    /// <summary>Hard cap so one export cannot OOM the server on pathological accounts.</summary>
    public const int MaxExportRows = 50000;

    public async Task<UserDataExportDto> BuildAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var itemsCount = await db.BoardItems.AsNoTracking().CountAsync(x => x.UserId == userId, cancellationToken);
        var eventsCount = await db.UserActivityEvents.AsNoTracking().CountAsync(x => x.UserId == userId, cancellationToken);
        var rowCount = itemsCount + eventsCount;
        if (rowCount > MaxExportRows)
        {
            throw new UserDataExportTooLargeException(rowCount, MaxExportRows);
        }

        var (today, _) = await UserDayContext.LoadAsync(db, userId, timeZone, cancellationToken);

        var items = await db.BoardItems.AsNoTracking()
            .Where(x => x.UserId == userId && x.DeletedAtUtc == null)
            .OrderBy(x => x.Section)
            .ThenBy(x => x.SortOrder)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var events = await db.UserActivityEvents.AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.OccurredAtUtc)
            .Select(e => new UserActivityEventRecord(e.OccurredAtUtc, e.EventType, e.BoardItemId, e.DurationSeconds, e.CustomLabel))
            .ToListAsync(cancellationToken);

        var settings = await db.Users.AsNoTracking()
            .Where(x => x.Id == userId)
            .Select(x => new { x.UserPreferences, x.NotificationSettings })
            .FirstOrDefaultAsync(cancellationToken);

        return new UserDataExportDto(
            DateTimeOffset.UtcNow,
            [.. items.Select(e => new BoardSyncItem(e.Section, BoardPersistenceService.ToStoredModel(e, today)))],
            events,
            AiPreferencesPrivacy.MaskForClient(settings?.UserPreferences),
            settings?.NotificationSettings ?? NotificationSettings.CreateDefault(),
            today);
    }
}

/// <summary>Export refused: the account exceeds <see cref="UserDataExportService.MaxExportRows"/> rows.</summary>
public sealed class UserDataExportTooLargeException(int rows, int max) : Exception(
    Loc.System["Export holds {0} rows, above the {1} row limit. Contact support for an assisted export.", rows, max])
{
}
