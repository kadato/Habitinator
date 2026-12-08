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

    public Task<IReadOnlyList<BoardItem>> BulkArchiveAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default) =>
        SetArchivedBulkAsync(userId, itemIds, archive: true, cancellationToken);

    public Task<IReadOnlyList<BoardItem>> BulkUnarchiveAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default) =>
        SetArchivedBulkAsync(userId, itemIds, archive: false, cancellationToken);

    public async Task<int> BulkDeleteAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return 0;
        }

        var distinctIds = itemIds.Distinct().ToList();
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && distinctIds.Contains(x.Id) && x.DeletedAtUtc == null)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return 0;
        }

        var now = BoardTimestamps.UtcNow();
        foreach (var entity in entities)
        {
            entity.DeletedAtUtc = now;
            entity.UpdatedAtUtc = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return entities.Count;
    }

    public async Task<IReadOnlyList<BoardItem>> BulkArchiveBestEffortAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var distinctIds = itemIds.Distinct().ToList();
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && distinctIds.Contains(x.Id) && x.DeletedAtUtc == null)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return [];
        }

        var now = BoardTimestamps.UtcNow();
        var changed = false;
        foreach (var entity in entities)
        {
            if (!entity.IsArchived)
            {
                entity.IsArchived = true;
                entity.UpdatedAtUtc = now;
                changed = true;
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        }

        return await ToModelsAsync(userId, entities, cancellationToken);
    }

    public async Task<IReadOnlyList<BoardItem>> BulkMoveAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        BoardSection targetSection,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var distinctIds = itemIds.Distinct().ToList();
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && distinctIds.Contains(x.Id) && x.DeletedAtUtc == null && !x.IsArchived)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return [];
        }

        var today = await TodayAsync(userId, cancellationToken);
        var now = BoardTimestamps.UtcNow();
        var changed = false;
        foreach (var entity in entities)
        {
            if (entity.Section != targetSection)
            {
                ApplySectionChange(entity, targetSection, today);
                entity.UpdatedAtUtc = now;
                changed = true;
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, invalidateActivityStats: false, cancellationToken);
        }

        return await ToModelsAsync(userId, entities, cancellationToken);
    }

    public async Task<IReadOnlyList<BoardItem>> BulkUpdateTagsAsync(
        Guid userId,
        IReadOnlyList<BulkTagEntry> updates,
        CancellationToken cancellationToken = default)
    {
        if (updates.Count == 0)
        {
            return [];
        }

        var byId = new Dictionary<Guid, string?>(updates.Count);
        foreach (var u in updates)
        {
            byId[u.ItemId] = CanonicalizeTags(u.Tags);
        }

        var ids = byId.Keys.ToList();
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && ids.Contains(x.Id) && x.DeletedAtUtc == null && !x.IsArchived)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return [];
        }

        var now = BoardTimestamps.UtcNow();
        var changed = false;
        foreach (var entity in entities)
        {
            var nextTags = byId[entity.Id];
            if (!string.Equals(entity.Tags, nextTags, StringComparison.Ordinal))
            {
                entity.Tags = nextTags;
                entity.UpdatedAtUtc = now;
                changed = true;
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        }

        return await ToModelsAsync(userId, entities, cancellationToken);
    }

    public async Task<IReadOnlyList<BoardItem>> BulkUpdateTodoDueDatesAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        DateOnly? dueDate,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var distinctIds = itemIds.Distinct().ToList();
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId
                        && distinctIds.Contains(x.Id)
                        && x.Section == BoardSection.Todo
                        && x.DeletedAtUtc == null
                        && !x.IsArchived)
            .ToListAsync(cancellationToken);

        if (entities.Count == 0)
        {
            return [];
        }

        var dueUtc = dueDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var now = BoardTimestamps.UtcNow();
        var changed = false;
        foreach (var entity in entities)
        {
            var repeat = (TodoRepeatType)entity.TodoRepeat;
            var anchorDay = repeat == TodoRepeatType.None
                ? null
                : TodoRepeatSchedule.AnchorDayFor(repeat, dueDate);
            if (entity.DailyStartDate != dueUtc || entity.TodoRepeatAnchorDay != anchorDay)
            {
                entity.DailyStartDate = dueUtc;
                entity.TodoRepeatAnchorDay = anchorDay;
                entity.UpdatedAtUtc = now;
                changed = true;
            }
        }

        if (changed)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await boardChangeNotifier.NotifyBoardChangedAsync(userId, invalidateActivityStats: false, cancellationToken);
        }

        return await ToModelsAsync(userId, entities, cancellationToken);
    }

    private async Task<IReadOnlyList<BoardItem>> ToModelsAsync(
        Guid userId,
        List<BoardItemEntity> entities,
        CancellationToken cancellationToken)
    {
        var (today, dayStart) = await UserDayContext.LoadAsync(dbContext, userId, timeZone, cancellationToken);
        var dailies = entities.Where(x => x.Section == BoardSection.Daily).ToList();
        var streaks = dailies.Count == 0
            ? EmptyDailyStreaks
            : await streakCalculator.BuildDailyStreakMapAsync(userId, dailies, today, dayStart, dbContext, cancellationToken);
        return entities.Select(e => ToModelWithToday(e, today, streaks)).ToList();
    }

    private async Task<IReadOnlyList<BoardItem>> SetArchivedBulkAsync(
        Guid userId,
        IReadOnlyList<Guid> itemIds,
        bool archive,
        CancellationToken cancellationToken)
    {
        var entities = await dbContext.BoardItems
            .Where(x => x.UserId == userId && itemIds.Contains(x.Id) && x.DeletedAtUtc == null && x.IsArchived != archive)
            .ToListAsync(cancellationToken);

        if (entities.Count != itemIds.Count)
        {
            var found = entities.Select(e => e.Id).ToHashSet();
            var missing = itemIds.FirstOrDefault(id => !found.Contains(id));
            throw new KeyNotFoundException($"Item not found: {missing:D}");
        }

        var now = BoardTimestamps.UtcNow();
        foreach (var entity in entities)
        {
            entity.IsArchived = archive;
            entity.UpdatedAtUtc = now;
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

    public async Task<BoardItem> CreateItemDetailedAsync( // NOSONAR: public board API whose positional parameter list is used by API routes, MCP tools, and tests.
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
        var input = new ItemCreateInput
        {
            Title = ZalgoSanitizer.SanitizeAndTrim(title),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : ZalgoSanitizer.SanitizeAndTrim(notes),
            Tags = CanonicalizeTags(tags),
            ChecklistJson = null,
            DateUtc = startOrDueDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            DailyRepeat = dailyRepeat,
            DailyRepeatInterval = dailyRepeatInterval,
            DailyWeekdays = dailyWeekdays,
            HabitResetPeriod = habitResetPeriod,
            TrackPlus = trackPlus,
            TrackMinus = trackMinus,
            Counter = counter,
            NegativeCounter = negativeCounter,
            HabitTargetCount = habitTargetCount
        };

        var today = await TodayAsync(userId, cancellationToken);
        var cleanChecklist = DailyChecklistJson.Normalize(checklistJson);
        if (cleanChecklist is not null && section == BoardSection.Daily)
        {
            cleanChecklist = DailyChecklistJson.StampUndatedDone(cleanChecklist, today);
        }

        input = input with { ChecklistJson = cleanChecklist };

        if (itemId is { } id)
        {
            var restored = await TryRestoreItemAsync(userId, section, id, input, cancellationToken);
            if (restored is not null)
            {
                return restored;
            }
        }

        return await CreateNewItemAsync(userId, section, input, itemId, today, cancellationToken);
    }

    private sealed record ItemCreateInput
    {
        public required string Title { get; init; }
        public required string? Notes { get; init; }
        public required string? Tags { get; init; }
        public required string? ChecklistJson { get; init; }
        public required DateTime? DateUtc { get; init; }
        public required DailyRepeatType? DailyRepeat { get; init; }
        public required int? DailyRepeatInterval { get; init; }
        public required int? DailyWeekdays { get; init; }
        public required HabitResetPeriod? HabitResetPeriod { get; init; }
        public required bool? TrackPlus { get; init; }
        public required bool? TrackMinus { get; init; }
        public required int? Counter { get; init; }
        public required int? NegativeCounter { get; init; }
        public required int? HabitTargetCount { get; init; }
    }

    private async Task<BoardItem?> TryRestoreItemAsync(
        Guid userId,
        BoardSection section,
        Guid id,
        ItemCreateInput input,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.BoardItems
            .FirstOrDefaultAsync(x => x.UserId == userId && x.Id == id, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        existing.DeletedAtUtc = null;
        existing.IsArchived = false;
        existing.Section = section;
        existing.Title = input.Title;
        existing.Notes = input.Notes;
        existing.Tags = input.Tags;
        if (input.ChecklistJson is not null)
        {
            existing.ChecklistJson = input.ChecklistJson;
        }

        ApplyExistingDailyOptions(existing, section, input);
        ApplyExistingHabitOptions(existing, input);
        existing.DailyStartDate = section == BoardSection.Habit ? existing.DailyStartDate : input.DateUtc;
        existing.UpdatedAtUtc = BoardTimestamps.UtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        var restored = await ToModelWithDailyStreaksAsync(userId, existing, cancellationToken);
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, cancellationToken);
        return restored;
    }

    private static void ApplyExistingDailyOptions(BoardItemEntity existing, BoardSection section, ItemCreateInput input)
    {
        if (input.DailyRepeat.HasValue)
        {
            existing.DailyRepeatType = (int)input.DailyRepeat.Value;
        }

        if (input.DailyRepeatInterval.HasValue)
        {
            existing.DailyRepeatInterval = input.DailyRepeatInterval.Value;
        }

        if (input.DailyWeekdays.HasValue)
        {
            if (section == BoardSection.Habit)
            {
                existing.HabitWeekdays = HabitSchedule.Normalize(input.DailyWeekdays.Value);
            }
            else
            {
                existing.DailyWeekdays = input.DailyWeekdays.Value;
            }
        }
    }

    private static void ApplyExistingHabitOptions(BoardItemEntity existing, ItemCreateInput input)
    {
        if (input.HabitResetPeriod.HasValue)
        {
            existing.ResetPeriod = (int)input.HabitResetPeriod.Value;
        }

        if (input.TrackPlus.HasValue)
        {
            existing.TrackPlus = input.TrackPlus.Value;
        }

        if (input.TrackMinus.HasValue)
        {
            existing.TrackMinus = input.TrackMinus.Value;
        }

        if (input.Counter.HasValue)
        {
            existing.Counter = input.Counter.Value;
        }

        if (input.NegativeCounter.HasValue)
        {
            existing.NegativeCounter = input.NegativeCounter.Value;
        }

        if (input.HabitTargetCount.HasValue)
        {
            existing.TargetCount = HabitGoal.Normalize(input.HabitTargetCount);
        }
    }

    private async Task<BoardItem> CreateNewItemAsync(
        Guid userId,
        BoardSection section,
        ItemCreateInput input,
        Guid? itemId,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var utcNow = BoardTimestamps.UtcNow();
        var entity = new BoardItemEntity
        {
            Id = itemId ?? Guid.NewGuid(),
            UserId = userId,
            Section = section,
            Title = input.Title,
            Notes = input.Notes,
            Tags = input.Tags,
            TrackPlus = input.TrackPlus ?? true,
            TrackMinus = input.TrackMinus ?? true,
            ResetPeriod = (int)(input.HabitResetPeriod ?? HabitResetPeriod.Daily),
            HabitPeriodStart = section == BoardSection.Habit
                ? ToUtcDate(HabitResetSchedule.PeriodStartFor(today, input.HabitResetPeriod ?? HabitResetPeriod.Daily))
                : null,
            IsCompleted = false,
            Counter = input.Counter ?? 0,
            NegativeCounter = input.NegativeCounter ?? 0,
            TargetCount = section == BoardSection.Habit ? HabitGoal.Normalize(input.HabitTargetCount) : null,
            HabitWeekdays = section == BoardSection.Habit ? HabitSchedule.Normalize(input.DailyWeekdays) : 0,
            DailyStartDate = section == BoardSection.Habit ? null : input.DateUtc,
            DailyRepeatType = (int)(input.DailyRepeat ?? DailyRepeatType.Daily),
            DailyRepeatInterval = input.DailyRepeatInterval ?? 1,
            DailyWeekdays = input.DailyWeekdays ?? 0,
            ChecklistJson = input.ChecklistJson,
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
        await boardChangeNotifier.NotifyBoardChangedAsync(userId, invalidateActivityStats: false, cancellationToken);
        AppTelemetry.RecordMutation(section.ToString(), "ok");
        return new BoardMutationResult(BoardMutationStatus.Ok, model);
    }
}
