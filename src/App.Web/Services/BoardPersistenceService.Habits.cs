using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task<BoardMutationResult> IncrementHabitPlusAsync(
        Guid userId,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        await IncrementHabitAsync(userId, itemId, trackPlus: true, expectedUpdatedAtUtc, cancellationToken);

    public async Task<BoardMutationResult> IncrementHabitMinusAsync(
        Guid userId,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        await IncrementHabitAsync(userId, itemId, trackPlus: false, expectedUpdatedAtUtc, cancellationToken);

    private async Task<BoardMutationResult> IncrementHabitAsync(
        Guid userId,
        Guid itemId,
        bool trackPlus,
        DateTimeOffset? expectedUpdatedAtUtc,
        CancellationToken cancellationToken)
    {
        var today = await TodayAsync(userId, cancellationToken);
        return await MutateItemAsync(
                userId,
                BoardSection.Habit,
                itemId,
                expectedUpdatedAtUtc,
                entity =>
                {
                    if (trackPlus ? !entity.TrackPlus : !entity.TrackMinus)
                    {
                        return Task.FromResult(false);
                    }

                    EnsureHabitPeriodCurrent(entity, today);
                    if (trackPlus)
                    {
                        entity.Counter++;
                        AddActivityEvent(userId, ActivityEventType.HabitPlus, itemId, customLabel: entity.Title);
                    }
                    else
                    {
                        entity.NegativeCounter++;
                        AddActivityEvent(userId, ActivityEventType.HabitMinus, itemId, customLabel: entity.Title);
                    }

                    return Task.FromResult(true);
                },
                entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
                cancellationToken);
    }

    public async Task<BoardMutationResult> UpdateHabitAsync(
        Guid userId,
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(userId, cancellationToken);
        return await MutateItemAsync(
                userId,
                BoardSection.Habit,
                itemId,
                args.ExpectedUpdatedAtUtc,
                async entity =>
                {
                    var (trackPlus, trackMinus) = ResolveHabitTracks(args.TrackPlus, args.TrackMinus);

                    var newCounter = Math.Max(0, args.Counter);
                    var newNegativeCounter = Math.Max(0, args.NegativeCounter);
                    var title = args.Title ?? entity.Title;

                    await SyncHabitEventsAsync(userId, itemId, ActivityEventType.HabitPlus, entity.Counter, newCounter, title, cancellationToken);
                    await SyncHabitEventsAsync(userId, itemId, ActivityEventType.HabitMinus, entity.NegativeCounter, newNegativeCounter, title, cancellationToken);

                    await ApplyCommonEditsAsync(entity, new CommonItemEditFields(title, args.Notes, args.Tags, args.ChecklistJson, args.SortOrder, args.Priority),
                        userId, BoardSection.Habit, cancellationToken);
                    entity.TrackPlus = trackPlus;
                    entity.TrackMinus = trackMinus;
                    entity.ResetPeriod = (int)args.ResetPeriod;
                    entity.Counter = newCounter;
                    entity.NegativeCounter = newNegativeCounter;
                    entity.TargetCount = HabitGoal.Normalize(args.TargetCount);
                    entity.HabitWeekdays = HabitSchedule.Normalize(args.Weekdays);
                    entity.Cue = string.IsNullOrWhiteSpace(args.Cue) ? null : args.Cue.Trim();
                    entity.MinimumVersion = string.IsNullOrWhiteSpace(args.MinimumVersion) ? null : args.MinimumVersion.Trim();
                    entity.HabitPeriodStart = ToUtcDate(HabitResetSchedule.PeriodStartFor(today, args.ResetPeriod));
                    return true;
                },
                entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
                cancellationToken);
    }

    private static (bool TrackPlus, bool TrackMinus) ResolveHabitTracks(bool trackPlus, bool trackMinus)
    {
        if (!trackPlus && !trackMinus)
        {
            return (true, true);
        }

        return (trackPlus, trackMinus);
    }

    private async Task SyncHabitEventsAsync(
        Guid userId,
        Guid itemId,
        ActivityEventType eventType,
        int currentCount,
        int newCount,
        string title,
        CancellationToken cancellationToken)
    {
        if (newCount < currentCount)
        {
            var removeCount = currentCount - newCount;
            var recentEvents = await dbContext.UserActivityEvents
                .Where(e => e.UserId == userId && e.BoardItemId == itemId && e.EventType == eventType)
                .OrderByDescending(e => e.OccurredAtUtc)
                .Take(removeCount)
                .ToListAsync(cancellationToken);
            dbContext.UserActivityEvents.RemoveRange(recentEvents);
        }
        else if (newCount > currentCount)
        {
            var addCount = newCount - currentCount;
            var now = DateTimeOffset.UtcNow;
            var events = new List<UserActivityEventEntity>(addCount);
            for (var i = 0; i < addCount; i++)
            {
                events.Add(new UserActivityEventEntity
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    OccurredAtUtc = now,
                    EventType = eventType,
                    BoardItemId = itemId,
                    CustomLabel = title
                });
            }

            dbContext.UserActivityEvents.AddRange(events);
        }
    }

    /// <summary>Zeroes habit counters when the stored period is older than today. A null anchor is initialized without wiping.</summary>
    private static void EnsureHabitPeriodCurrent(BoardItemEntity entity, DateOnly today)
    {
        var period = ResolveResetPeriod(entity);
        var anchor = HabitAnchor(entity);
        if (anchor is null)
        {
            entity.HabitPeriodStart = ToUtcDate(HabitResetSchedule.PeriodStartFor(today, period));
            return;
        }

        if (HabitResetSchedule.NeedsReset(anchor, today, period))
        {
            entity.Counter = 0;
            entity.NegativeCounter = 0;
            entity.HabitPeriodStart = ToUtcDate(HabitResetSchedule.PeriodStartFor(today, period));
        }
    }
}
