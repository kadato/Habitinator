using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task LogTimerSessionAsync(
        Guid userId,
        TimeSpan duration,
        Guid? boardItemId,
        string? customLabel = null,
        Guid? eventId = null,
        CancellationToken cancellationToken = default)
    {
        var sec = DurationSeconds(duration);
        if (sec == 0)
        {
            return;
        }

        await LogActivityCoreAsync(
            userId,
            ActivityEventType.TimerSession,
            boardItemId,
            sec,
            customLabel,
            eventId,
            occurredAtUtc: null,
            cancellationToken);
    }

    internal static int DurationSeconds(TimeSpan duration) =>
        (int)Math.Min(int.MaxValue, Math.Max(0, duration.TotalSeconds));

    public Task LogActivityAsync(
        Guid userId,
        ActivityEventType type,
        Guid? boardItemId,
        int? durationSeconds = null,
        string? itemTitleSnapshot = null,
        Guid? eventId = null,
        CancellationToken cancellationToken = default) =>
        LogActivityCoreAsync(
            userId,
            type,
            boardItemId,
            durationSeconds,
            itemTitleSnapshot,
            eventId,
            occurredAtUtc: null,
            cancellationToken);

    /// <summary>
    ///     Logs an event on a past local date. The method sets the event time two hours
    ///     after the user's day start. The timezone and day-start rules then place the
    ///     event on the requested day.
    /// </summary>
    public async Task LogActivityOnDateAsync(
        Guid userId,
        ActivityEventType type,
        Guid? boardItemId,
        DateOnly localDate,
        string? customLabel = null,
        Guid? eventId = null,
        CancellationToken cancellationToken = default)
    {
        var (_, dayStart) = await TodayAndDayStartAsync(userId, cancellationToken);
        var offset = timeZone.ConvertToLocal(DateTimeOffset.UtcNow).Offset;
        var localTime = localDate.ToDateTime(TimeOnly.MinValue)
            .Add(dayStart ?? TimeSpan.Zero)
            .AddHours(2);
        var occurredAtUtc = timeZone.ConvertToUtc(new DateTimeOffset(localTime, offset));

        await LogActivityCoreAsync(
            userId,
            type,
            boardItemId,
            durationSeconds: null,
            customLabel,
            eventId,
            occurredAtUtc,
            cancellationToken);
    }

    private async Task LogActivityCoreAsync(
        Guid userId,
        ActivityEventType type,
        Guid? boardItemId,
        int? durationSeconds,
        string? customLabel,
        Guid? eventId,
        DateTimeOffset? occurredAtUtc,
        CancellationToken cancellationToken)
    {
        if (eventId is { } id && await ActivityEventExistsAsync(userId, id, cancellationToken))
        {
            return;
        }

        AddActivityEvent(userId, type, boardItemId, durationSeconds, customLabel, occurredAtUtc, eventId);
        await SaveActivityEventAsync(eventId, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
    }

    private Task<bool> ActivityEventExistsAsync(Guid userId, Guid eventId, CancellationToken cancellationToken) =>
        dbContext.UserActivityEvents.AnyAsync(x => x.UserId == userId && x.EventId == eventId, cancellationToken);

    private async Task SaveActivityEventAsync(Guid? eventId, CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (eventId is not null && PostgresErrors.IsUniqueViolation(ex))
        {
            // Another request with the same event id inserted first. The event is already logged.
            foreach (var entry in dbContext.ChangeTracker.Entries<UserActivityEventEntity>()
                         .Where(e => e.State == EntityState.Added))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private void AddActivityEvent(
        Guid userId,
        ActivityEventType type,
        Guid? boardItemId,
        int? durationSeconds = null,
        string? customLabel = null,
        DateTimeOffset? occurredAtUtc = null,
        Guid? eventId = null)
    {
        dbContext.UserActivityEvents.Add(new UserActivityEventEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OccurredAtUtc = occurredAtUtc ?? DateTimeOffset.UtcNow,
            EventType = type,
            BoardItemId = boardItemId,
            DurationSeconds = type == ActivityEventType.TimerSession ? durationSeconds : null,
            CustomLabel = customLabel,
            EventId = eventId
        });
    }
}
