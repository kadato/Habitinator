using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task<BoardMutationResult> CompleteDailyForDateAsync(
        Guid userId,
        Guid itemId,
        DateOnly completedOn,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(userId, cancellationToken);
        if (completedOn >= today)
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var (entity, conflict) = await LoadAndCheckAsync(userId, BoardSection.Daily, itemId, expectedUpdatedAtUtc, cancellationToken);
        if (entity is null || conflict is not null)
        {
            return conflict ?? new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var model = ToModelForDailyCheck(entity, today);
        if (completedOn >= today || model.DailyLastCompletedOn == completedOn)
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var keepsTodayCheck = model.DailyLastCompletedOn == today;
        if (!keepsTodayCheck)
        {
            entity.DailyLastCompletedOn = completedOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            entity.IsCompleted = false;
        }
        entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        AddActivityEvent(userId, ActivityEventType.DailyComplete, itemId, null, entity.Title,
            DailyStreakCalculator.BackdatedDailyEventOccurredAt(completedOn));
        var streakMap = await ComputeDailyStreakMapAsync(userId, entity, cancellationToken);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            DiscardPendingMutationChanges();
            return await BuildConflictFromDatabaseAsync(userId, BoardSection.Daily, itemId, cancellationToken);
        }

        var completed = ToModelWithDailyStreaksAsync(entity, streakMap, today);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return new BoardMutationResult(BoardMutationStatus.Ok, completed);
    }

    public async Task<BoardMutationResult> SkipDailyForDateAsync(
        Guid userId,
        Guid itemId,
        DateOnly skippedOn,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(userId, cancellationToken);
        if (skippedOn > today)
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var (entity, conflict) = await LoadAndCheckAsync(userId, BoardSection.Daily, itemId, expectedUpdatedAtUtc, cancellationToken);
        if (entity is null || conflict is not null)
        {
            return conflict ?? new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        entity.IsCompleted = false;
        if (skippedOn == today)
        {
            entity.DailySkippedOn = ToUtcDate(today);
        }
        entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        AddActivityEvent(userId, ActivityEventType.DailySkip, itemId, null, entity.Title,
            skippedOn == today ? null : DailyStreakCalculator.BackdatedDailyEventOccurredAt(skippedOn));
        var streakMap = await ComputeDailyStreakMapAsync(userId, entity, cancellationToken);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            DiscardPendingMutationChanges();
            return await BuildConflictFromDatabaseAsync(userId, BoardSection.Daily, itemId, cancellationToken);
        }

        var skipped = ToModelWithDailyStreaksAsync(entity, streakMap, today);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return new BoardMutationResult(BoardMutationStatus.Ok, skipped);
    }

    public async Task<BoardMutationResult> PostponeDailyAsync(
        Guid userId,
        Guid itemId,
        DateOnly until,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(userId, cancellationToken);
        if (until != today.AddDays(1))
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var (entity, conflict) = await LoadAndCheckAsync(userId, BoardSection.Daily, itemId, expectedUpdatedAtUtc, cancellationToken);
        if (entity is null || conflict is not null)
        {
            return conflict ?? new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        if (IsDailyEntityCompleteForToday(entity, today))
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var model = ToModelForDailyCheck(entity, today);
        if (!DailySchedule.IsDueOnDate(model, today))
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var previousUntil = entity.DailyPostponedUntil is { } pu ? DateOnly.FromDateTime(pu) : (DateOnly?)null;
        var previousFrom = entity.DailyPostponedFrom is { } pf ? DateOnly.FromDateTime(pf) : (DateOnly?)null;
        var from = previousUntil == today ? previousFrom ?? today.AddDays(-1) : today;

        entity.DailyPostponedFrom = ToUtcDate(from);
        entity.DailyPostponedUntil = ToUtcDate(until);
        entity.IsCompleted = false;
        entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        // The occurrence is not done, but today is neutral for the streak. Use the real
        // timestamp. A completion later today then sorts after this event and counts.
        AddActivityEvent(userId, ActivityEventType.DailySkip, itemId, null, entity.Title);
        var streakMap = await ComputeDailyStreakMapAsync(userId, entity, cancellationToken);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            DiscardPendingMutationChanges();
            return await BuildConflictFromDatabaseAsync(userId, BoardSection.Daily, itemId, cancellationToken);
        }

        var postponed = ToModelWithDailyStreaksAsync(entity, streakMap, today);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return new BoardMutationResult(BoardMutationStatus.Ok, postponed);
    }

    public async Task<BoardMutationResult> ToggleItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (section == BoardSection.Habit)
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        IReadOnlyDictionary<Guid, int>? streakMap = null;
        DateOnly today = default;
        return await MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            async entity =>
            {
                today = await TodayAsync(userId, cancellationToken);
                if (section == BoardSection.Daily)
                {
                    ToggleDaily(entity, today, userId, itemId);
                    streakMap = await ComputeDailyStreakMapAsync(userId, entity, cancellationToken);
                }
                else
                {
                    ToggleTodo(entity, userId, itemId, today);
                }

                return true;
            },
            entity => streakMap is not null
                ? Task.FromResult(ToModelWithDailyStreaksAsync(entity, streakMap, today))
                : ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    ///     Computes the event-derived streak for a daily entity and applies it to
    ///     <see cref="BoardItemEntity.Counter" />. The counter keeps the board, the edit dialog,
    ///     and statistics aligned after a check or uncheck. The computation includes events that
    ///     were added but not yet saved. This avoids Max(computed, counter) sticking on an old
    ///     manual value. The caller persists the counter in its own SaveChanges round-trip.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, int>> ComputeDailyStreakMapAsync(
        Guid userId,
        BoardItemEntity dailyEntity,
        CancellationToken cancellationToken)
    {
        var (today, dayStart) = await TodayAndDayStartAsync(userId, cancellationToken);
        var singleDailyList = new List<BoardItemEntity> { dailyEntity };
        var map = await streakCalculator.BuildDailyStreakMapAsync(userId, singleDailyList, today, dayStart, dbContext, cancellationToken);
        if (map.TryGetValue(dailyEntity.Id, out var streak))
        {
            dailyEntity.Counter = streak;
            dailyEntity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        }

        return map;
    }

    public async Task<BoardMutationResult> UpdateDailyAsync(
        Guid userId,
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default)
    {
        return await MutateItemAsync(
            userId,
            BoardSection.Daily,
            itemId,
            args.ExpectedUpdatedAtUtc,
            async entity =>
            {
                var today = await TodayAsync(userId, cancellationToken);
                var wasCompleteForToday = IsDailyEntityCompleteForToday(entity, today);

                var n = Math.Max(1, Math.Min(999, args.RepeatInterval));
                var startUtc = args.StartDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                var streakClamped = Math.Max(0, Math.Min(9999, args.Counter));
                var weekdays = DailyWeekdays.Normalize(args.Weekdays);

                DateOnly? newStartD = startUtc is { } su ? DateOnly.FromDateTime(su) : null;

                await ApplyCommonEditsAsync(entity, new CommonItemEditFields(args.Title, args.Notes, args.Tags, args.ChecklistJson, args.SortOrder, args.Priority),
                    userId, BoardSection.Daily, cancellationToken, checklistDoneOn: today);
                entity.DailyStartDate = startUtc;
                entity.DailyRepeatType = (int)args.Repeat;
                entity.DailyRepeatInterval = n;
                entity.DailyWeekdays = weekdays;
                entity.Counter = streakClamped;
                if (args.RestoreOccurrenceState)
                {
                    entity.DailyPostponedUntil = args.PostponedUntil?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                    entity.DailyPostponedFrom = args.PostponedFrom?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                    entity.DailySkippedOn = args.SkippedOn?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                }

                // Always reconcile the streak backfill, even when Counter and the schedule
                // look unchanged. Otherwise a save that only renames the item skips it.
                // A run skipped earlier can also leave no DailyComplete rows, so statistics
                // and the heatmap no longer match the daily streak.
                var streakNotAfter = today.AddDays(-1);
                await streakCalculator.ReconcileDailyStreakBackfillAsync(dbContext, userId, itemId,
                    new DailyBackfillArgs(newStartD, args.Repeat, n, streakClamped, weekdays),
                    streakNotAfter, cancellationToken);
                DailyStreakCalculationService.ApplyManualStreakToEntity(entity,
                    new ManualStreakArgs(newStartD, args.Repeat, n, streakClamped, today, wasCompleteForToday, weekdays));
                return true;
            },
            entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);
    }

    private static bool IsDailyEntityCompleteForToday(BoardItemEntity entity, DateOnly today)
    {
        var lastCompleted = entity.DailyLastCompletedOn is { } l ? DateOnly.FromDateTime(l) : (DateOnly?)null;
        return DailySchedule.IsCompletedForToday(lastCompleted, entity.IsCompleted, today);
    }

    private void ToggleDaily(BoardItemEntity entity, DateOnly today, Guid userId, Guid itemId)
    {
        var wasCompleteForToday = IsDailyEntityCompleteForToday(entity, today);
        var lastCompleted = entity.DailyLastCompletedOn is { } l ? DateOnly.FromDateTime(l) : (DateOnly?)null;
        var (newLastCompleted, newIsCompleted) = DailySchedule.ToggleForToday(
            lastCompleted, entity.IsCompleted, today);
        entity.DailyLastCompletedOn = newLastCompleted?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        entity.IsCompleted = newIsCompleted;
        // Completing or reopening today's occurrence clears the postponement and skip.
        entity.DailyPostponedUntil = null;
        entity.DailyPostponedFrom = null;
        entity.DailySkippedOn = null;

        AddActivityEvent(userId,
            wasCompleteForToday ? ActivityEventType.DailyUncomplete : ActivityEventType.DailyComplete,
            itemId,
            customLabel: entity.Title);
    }

    private void ToggleTodo(BoardItemEntity entity, Guid userId, Guid itemId, DateOnly today)
    {
        // The board shows a completed repeating to-do as open once its next occurrence is due,
        // while the row still holds the previous occurrence. Advance the row first so the check
        // completes the occurrence the user saw, not the one that already passed.
        if (TodoRepeatSchedule.RollForwardDueDate(
                entity.IsCompleted,
                ToDateOnly(entity.DailyStartDate),
                (TodoRepeatType)entity.TodoRepeat,
                entity.TodoRepeatInterval,
                ToDateOnly(entity.TodoLastCompletedOn),
                ToDateOnly(entity.TodoRepeatEndDate),
                today,
                entity.TodoRepeatAnchorDay) is { } due)
        {
            entity.IsCompleted = false;
            entity.DailyStartDate = ToUtcDate(due);
            entity.TodoLastCompletedOn = null;
        }

        var wasCompleted = entity.IsCompleted;
        entity.IsCompleted = !entity.IsCompleted;
        entity.TodoLastCompletedOn = entity.IsCompleted
            ? ToUtcDate(today)
            : null;
        AddActivityEvent(userId,
            wasCompleted ? ActivityEventType.TodoUncomplete : ActivityEventType.TodoComplete,
            itemId,
            customLabel: entity.Title);
    }
}
