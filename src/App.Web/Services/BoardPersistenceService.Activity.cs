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
            new ActivityLogWrite(
                userId,
                ActivityEventType.TimerSession,
                boardItemId,
                sec,
                customLabel,
                eventId,
                OccurredAtUtc: null),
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
            new ActivityLogWrite(
                userId,
                type,
                boardItemId,
                durationSeconds,
                itemTitleSnapshot,
                eventId,
                OccurredAtUtc: null),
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
            new ActivityLogWrite(
                userId,
                type,
                boardItemId,
                Duration: null,
                customLabel,
                eventId,
                occurredAtUtc),
            cancellationToken);
    }

    private sealed record ActivityLogWrite(
        Guid UserId,
        ActivityEventType Type,
        Guid? BoardItemId,
        int? Duration,
        string? CustomLabel,
        Guid? EventId,
        DateTimeOffset? OccurredAtUtc);

    private async Task LogActivityCoreAsync(
        ActivityLogWrite request,
        CancellationToken cancellationToken)
    {
        if (request.EventId is { } id && await ActivityEventExistsAsync(request.UserId, id, cancellationToken))
        {
            return;
        }

        AddActivityEvent(
            request.UserId,
            request.Type,
            request.BoardItemId,
            request.Duration,
            request.CustomLabel,
            request.OccurredAtUtc,
            request.EventId);
        await SaveActivityEventAsync(request.EventId, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(request.UserId, cancellationToken);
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
