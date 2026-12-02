using System.Collections.Frozen;

using App.Shared.RCL;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Data;

using Microsoft.EntityFrameworkCore;

namespace App.Web.Services;

public sealed partial class BoardPersistenceService
{
    public async Task<BoardItem> CreateItemAsync(Guid userId, BoardSection section, string title,
        Guid? itemId = null,
        CancellationToken cancellationToken = default)
    {
        var utcNow = BoardTimestamps.UtcNow();
        if (itemId is { } id)
        {
            // Idempotent create replay. The same client id may already exist, so restore it.
            // A concurrent writer can touch the row between load and save, so retry a few times.
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var existing = await dbContext.BoardItems
                    .FirstOrDefaultAsync(x => x.UserId == userId && x.Id == id, cancellationToken);
                if (existing is null)
                {
                    break;
                }

                existing.DeletedAtUtc = null;
                existing.IsArchived = false;
                existing.Section = section;
                existing.Title = ZalgoSanitizer.SanitizeAndTrim(title);
                existing.UpdatedAtUtc = BoardTimestamps.UtcNow();
                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (attempt >= 3)
                    {
                        DiscardPendingMutationChanges();
                        throw;
                    }

                    await dbContext.Entry(existing).ReloadAsync(cancellationToken);
                    continue;
                }

                var restored = await ToModelWithDailyStreaksAsync(userId, existing, cancellationToken);
                await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
                return restored;
            }
        }

        var entity = new BoardItemEntity
        {
            Id = itemId ?? Guid.NewGuid(),
            UserId = userId,
            Section = section,
            Title = ZalgoSanitizer.SanitizeAndTrim(title),
            Notes = null,
            Tags = null,
            TrackPlus = true,
            TrackMinus = true,
            ResetPeriod = (int)HabitResetPeriod.Daily,
            HabitPeriodStart = section == BoardSection.Habit
                ? ToUtcDate(await TodayAsync(userId, cancellationToken))
                : null,
            IsCompleted = false,
            Counter = 0,
            NegativeCounter = 0,
            // Null means "due from UTC today". It does not block streak backfill or stats for prior days. See DailySchedule.
            DailyStartDate = null,
            DailyRepeatType = (int)DailyRepeatType.Daily,
            DailyRepeatInterval = 1,
            ChecklistJson = null,
            DailyLastCompletedOn = null,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
            SortOrder = await GetInitialSortOrderAsync(userId, section, cancellationToken)
        };

        dbContext.BoardItems.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);
        var created = await ToModelWithDailyStreaksAsync(userId, entity, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return created;
    }

    public Task<BoardMutationResult> RenameItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        string title,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            entity =>
            {
                entity.Title = ZalgoSanitizer.SanitizeAndTrim(title);
                return Task.FromResult(true);
            },
            entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);

    public Task<BoardMutationResult> DeleteItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            entity =>
            {
                entity.DeletedAtUtc = entity.UpdatedAtUtc;
                return Task.FromResult(true);
            },
            null,
            cancellationToken);

    public Task<BoardMutationResult> ArchiveItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            entity =>
            {
                entity.IsArchived = true;
                return Task.FromResult(true);
            },
            entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);

    public Task<BoardMutationResult> UnarchiveItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            entity =>
            {
                entity.IsArchived = false;
                return Task.FromResult(true);
            },
            entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);

    /// <summary>
    ///     Converts an item to <paramref name="targetSection" /> in place. The common fields
    ///     stay and every section-specific field resets to the defaults a new item gets, so
    ///     completion, counters, schedules, and dates do not leak across sections.
    /// </summary>
    public Task<BoardMutationResult> MoveItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        BoardSection targetSection,
        DateTimeOffset? expectedUpdatedAtUtc = null,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
            userId,
            section,
            itemId,
            expectedUpdatedAtUtc,
            async entity =>
            {
                if (entity.Section != targetSection)
                {
                    ApplySectionChange(entity, targetSection, await TodayAsync(userId, cancellationToken));
                }

                return true;
            },
            entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
            cancellationToken);

    private static void ApplySectionChange(BoardItemEntity entity, BoardSection targetSection, DateOnly today)
    {
        entity.Section = targetSection;
        entity.IsCompleted = false;
        entity.Counter = 0;
        entity.NegativeCounter = 0;
        entity.TrackPlus = true;
        entity.TrackMinus = true;
        entity.ResetPeriod = (int)HabitResetPeriod.Daily;
        entity.HabitPeriodStart = targetSection == BoardSection.Habit ? ToUtcDate(today) : null;
        entity.TargetCount = null;
        entity.HabitWeekdays = 0;
        entity.DailyStartDate = null;
        entity.DailyRepeatType = (int)DailyRepeatType.Daily;
        entity.DailyRepeatInterval = 1;
        entity.DailyWeekdays = 0;
        entity.DailyLastCompletedOn = null;
        entity.DailyPostponedUntil = null;
        entity.DailyPostponedFrom = null;
        entity.DailySkippedOn = null;
        entity.TodoRepeat = (int)TodoRepeatType.None;
        entity.TodoRepeatInterval = 1;
        entity.TodoRepeatAnchorDay = null;
        entity.TodoRepeatEndDate = null;
        entity.TodoLastCompletedOn = null;
    }

    public async Task<IReadOnlyList<BoardItem>> BulkArchiveAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && itemIds.Contains(x.Id) && x.DeletedAtUtc == null && !x.IsArchived)
            .ToListAsync(cancellationToken);

        if (entities.Count != itemIds.Count)
        {
            var found = entities.Select(e => e.Id).ToHashSet();
            var missing = itemIds.FirstOrDefault(id => !found.Contains(id));
            throw new KeyNotFoundException($"Item not found: {missing:D}");
        }

        foreach (var entity in entities)
        {
            entity.IsArchived = true;
            entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);

        var (today, dayStart) = await UserDayContext.LoadAsync(dbContext, userId, timeZone, cancellationToken);
        var dailies = entities.Where(x => x.Section == BoardSection.Daily).ToList();
        var streaks = dailies.Count == 0
            ? EmptyDailyStreaks
            : await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, dbContext, cancellationToken);

        return entities.Select(e => ToModelWithToday(e, today, streaks)).ToList();
    }

    public async Task<IReadOnlyList<BoardItem>> BulkUnarchiveAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && itemIds.Contains(x.Id) && x.DeletedAtUtc == null && x.IsArchived)
            .ToListAsync(cancellationToken);

        if (entities.Count != itemIds.Count)
        {
            var found = entities.Select(e => e.Id).ToHashSet();
            var missing = itemIds.FirstOrDefault(id => !found.Contains(id));
            throw new KeyNotFoundException($"Item not found: {missing:D}");
        }

        foreach (var entity in entities)
        {
            entity.IsArchived = false;
            entity.UpdatedAtUtc = BoardTimestamps.UtcNow();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);

        var (today, dayStart) = await UserDayContext.LoadAsync(dbContext, userId, timeZone, cancellationToken);
        var dailies = entities.Where(x => x.Section == BoardSection.Daily).ToList();
        var streaks = dailies.Count == 0
            ? EmptyDailyStreaks
            : await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, dbContext, cancellationToken);

        return entities.Select(e => ToModelWithToday(e, today, streaks)).ToList();
    }

    public Task<BoardMutationResult> UpdateTodoAsync(
        Guid userId,
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default) =>
        MutateItemAsync(
                userId,
                BoardSection.Todo,
                itemId,
                args.ExpectedUpdatedAtUtc,
                async entity =>
                {
                    var dueUtc = args.DueDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                    var repeat = TodoRepeatSchedule.EffectiveRepeat(args.Repeat, args.DueDate);

                    await ApplyCommonEditsAsync(entity, new CommonItemEditFields(args.Title, args.Notes, args.Tags, args.ChecklistJson, args.SortOrder, args.Priority),
                        userId, BoardSection.Todo, cancellationToken);
                    entity.DailyStartDate = dueUtc;
                    entity.TodoRepeat = (int)repeat;
                    entity.TodoRepeatInterval = TodoRepeatSchedule.NormalizeInterval(args.RepeatInterval);
                    entity.TodoRepeatAnchorDay = repeat == TodoRepeatType.None
                        ? null
                        : TodoRepeatSchedule.NormalizeAnchorDay(args.RepeatAnchorDay);
                    entity.TodoRepeatEndDate = repeat == TodoRepeatType.None
                        ? null
                        : args.RepeatEndDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

                    return true;
                },
                entity => ToModelWithDailyStreaksAsync(userId, entity, cancellationToken),
                cancellationToken);

    private readonly record struct CommonItemEditFields(
        string Title,
        string? Notes,
        string? Tags,
        string? ChecklistJson,
        double? SortOrder,
        BoardPriority Priority);

    /// <param name="checklistDoneOn">
    ///     Local day for a daily checklist. Undated checks get this day so they stay current in
    ///     the daily's cycle. Null for habits and to-dos, whose checks do not reset.
    /// </param>
    private async Task ApplyCommonEditsAsync(
        BoardItemEntity entity,
        CommonItemEditFields fields,
        Guid userId,
        BoardSection section,
        CancellationToken cancellationToken,
        DateOnly? checklistDoneOn = null)
    {
        entity.Title = ZalgoSanitizer.SanitizeAndTrim(fields.Title);
        entity.Notes = string.IsNullOrWhiteSpace(fields.Notes) ? null : ZalgoSanitizer.SanitizeAndTrim(fields.Notes);
        entity.Tags = CanonicalizeTags(fields.Tags);
        entity.Priority = (int)BoardPriorityRules.Normalize(fields.Priority);
        entity.ChecklistJson = DailyChecklistJson.Normalize(fields.ChecklistJson);
        if (entity.ChecklistJson is not null && checklistDoneOn is { } doneOn)
        {
            entity.ChecklistJson = DailyChecklistJson.StampUndatedDone(entity.ChecklistJson, doneOn);
        }

        await UpdateSortOrderIfNeededAsync(userId, section, entity, fields.SortOrder, cancellationToken);
    }

    internal static string? CanonicalizeTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var canonical = App.Shared.RCL.Models.BoardTagUtil.Canonicalize(ZalgoSanitizer.SanitizeAndTrim(raw));
        if (string.IsNullOrWhiteSpace(canonical))
        {
            return null;
        }

        if (canonical.Length > App.Shared.RCL.Models.BoardTagUtil.MaxTagsLength)
        {
            throw new InvalidOperationException($"Tags exceed {App.Shared.RCL.Models.BoardTagUtil.MaxTagsLength} chars.");
        }

        return canonical;
    }

    public async Task<BoardItem> CreateItemDetailedAsync(
        Guid userId,
        BoardSection section,
        string title,
        string? notes,
        string? tags,
        DateOnly? startOrDueDate,
        Guid? itemId,
        string? checklistJson = null,
        DailyRepeatType? dailyRepeat = null,
        int? dailyRepeatInterval = null,
        int? dailyWeekdays = null,
        HabitResetPeriod? habitResetPeriod = null,
        bool? trackPlus = null,
        bool? trackMinus = null,
        int? counter = null,
        int? negativeCounter = null,
        int? habitTargetCount = null,
        CancellationToken cancellationToken = default)
    {
        var cleanTitle = ZalgoSanitizer.SanitizeAndTrim(title);
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : ZalgoSanitizer.SanitizeAndTrim(notes);
        var cleanTags = CanonicalizeTags(tags);
        var dateUtc = startOrDueDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var today = await TodayAsync(userId, cancellationToken);
        var cleanChecklist = DailyChecklistJson.Normalize(checklistJson);
        if (cleanChecklist is not null && section == BoardSection.Daily)
        {
            cleanChecklist = DailyChecklistJson.StampUndatedDone(cleanChecklist, today);
        }

        if (itemId is { } id)
        {
            var existing = await dbContext.BoardItems
                .FirstOrDefaultAsync(x => x.UserId == userId && x.Id == id, cancellationToken);
            if (existing is not null)
            {
                existing.DeletedAtUtc = null;
                existing.IsArchived = false;
                existing.Section = section;
                existing.Title = cleanTitle;
                existing.Notes = cleanNotes;
                existing.Tags = cleanTags;
                if (cleanChecklist is not null)
                {
                    existing.ChecklistJson = cleanChecklist;
                }
                if (dailyRepeat.HasValue)
                {
                    existing.DailyRepeatType = (int)dailyRepeat.Value;
                }

                if (dailyRepeatInterval.HasValue)
                {
                    existing.DailyRepeatInterval = dailyRepeatInterval.Value;
                }

                if (dailyWeekdays.HasValue)
                {
                    if (section == BoardSection.Habit)
                    {
                        existing.HabitWeekdays = HabitSchedule.Normalize(dailyWeekdays.Value);
                    }
                    else
                    {
                        existing.DailyWeekdays = dailyWeekdays.Value;
                    }
                }

                if (habitResetPeriod.HasValue)
                {
                    existing.ResetPeriod = (int)habitResetPeriod.Value;
                }

                if (trackPlus.HasValue)
                {
                    existing.TrackPlus = trackPlus.Value;
                }

                if (trackMinus.HasValue)
                {
                    existing.TrackMinus = trackMinus.Value;
                }

                if (counter.HasValue)
                {
                    existing.Counter = counter.Value;
                }

                if (negativeCounter.HasValue)
                {
                    existing.NegativeCounter = negativeCounter.Value;
                }

                if (habitTargetCount.HasValue)
                {
                    existing.TargetCount = HabitGoal.Normalize(habitTargetCount);
                }

                existing.DailyStartDate = section == BoardSection.Habit ? existing.DailyStartDate : dateUtc;
                existing.UpdatedAtUtc = BoardTimestamps.UtcNow();
                await dbContext.SaveChangesAsync(cancellationToken);
                var restored = await ToModelWithDailyStreaksAsync(userId, existing, cancellationToken);
                await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
                return restored;
            }
        }

        var utcNow = BoardTimestamps.UtcNow();
        var entity = new BoardItemEntity
        {
            Id = itemId ?? Guid.NewGuid(),
            UserId = userId,
            Section = section,
            Title = cleanTitle,
            Notes = cleanNotes,
            Tags = cleanTags,
            TrackPlus = trackPlus ?? true,
            TrackMinus = trackMinus ?? true,
            ResetPeriod = (int)(habitResetPeriod ?? HabitResetPeriod.Daily),
            HabitPeriodStart = section == BoardSection.Habit
                ? ToUtcDate(HabitResetSchedule.PeriodStartFor(today, habitResetPeriod ?? HabitResetPeriod.Daily))
                : null,
            IsCompleted = false,
            Counter = counter ?? 0,
            NegativeCounter = negativeCounter ?? 0,
            TargetCount = section == BoardSection.Habit ? HabitGoal.Normalize(habitTargetCount) : null,
            HabitWeekdays = section == BoardSection.Habit ? HabitSchedule.Normalize(dailyWeekdays) : 0,
            DailyStartDate = section == BoardSection.Habit ? null : dateUtc,
            DailyRepeatType = (int)(dailyRepeat ?? DailyRepeatType.Daily),
            DailyRepeatInterval = dailyRepeatInterval ?? 1,
            DailyWeekdays = dailyWeekdays ?? 0,
            ChecklistJson = cleanChecklist,
            DailyLastCompletedOn = null,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
            SortOrder = await GetInitialSortOrderAsync(userId, section, cancellationToken)
        };

        dbContext.BoardItems.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken);
        var created = await ToModelWithDailyStreaksAsync(userId, entity, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return created;
    }

    public async Task<BoardMutationResult> ReorderItemAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        int position,
        CancellationToken cancellationToken = default)
    {
        var ids = await dbContext.BoardItems.AsNoTracking()
            .Where(x => x.UserId == userId && x.Section == section && x.DeletedAtUtc == null && !x.IsArchived)
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.SortOrder })
            .ToListAsync(cancellationToken);
        var index = ids.FindIndex(x => x.Id == itemId);
        if (index < 0)
        {
            AppTelemetry.RecordMutation(section.ToString(), "not_found");
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }

        var orderedIds = ids.Select(x => x.Id).ToList();
        var movingId = orderedIds[index];
        orderedIds.RemoveAt(index);
        var insertAt = Math.Clamp(position, 0, orderedIds.Count);
        orderedIds.Insert(insertAt, movingId);

        double? prev = insertAt > 0 ? ids.First(x => x.Id == orderedIds[insertAt - 1]).SortOrder : null;
        double? next = insertAt < orderedIds.Count - 1 ? ids.First(x => x.Id == orderedIds[insertAt + 1]).SortOrder : null;
        var newSortOrder = (prev, next) switch
        {
            (not null, not null) => (prev.Value + next.Value) / 2.0,
            (not null, null) => prev.Value + 1.0,
            (null, not null) => next.Value - 1.0,
            _ => insertAt,
        };
        var now = BoardTimestamps.UtcNow();
        await dbContext.BoardItems
            .Where(x => x.UserId == userId && x.Id == itemId)
            .ExecuteUpdateAsync(x => x.SetProperty(e => e.SortOrder, newSortOrder).SetProperty(e => e.UpdatedAtUtc, now), cancellationToken);

        var needsRebalance = (prev.HasValue && Math.Abs(newSortOrder - prev.Value) < 1e-9)
            || (next.HasValue && Math.Abs(newSortOrder - next.Value) < 1e-9);
        if (needsRebalance)
        {
            await RebalanceSortOrdersAsync(userId, section, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var moving = await dbContext.BoardItems.FirstOrDefaultAsync(x => x.UserId == userId && x.Id == itemId, cancellationToken);
        if (moving is null)
        {
            return new BoardMutationResult(BoardMutationStatus.NotFound, null);
        }
        var model = await ToModelWithDailyStreaksAsync(userId, moving, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        AppTelemetry.RecordMutation(section.ToString(), "ok");
        return new BoardMutationResult(BoardMutationStatus.Ok, model);
    }
}
