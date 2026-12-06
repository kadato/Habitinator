using App.Shared.RCL.Models;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    public Task<BoardItem> CreateItemAsync(BoardSection section, string title, Guid? itemId = null,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) =>
            {
                var id = itemId ?? Guid.NewGuid();
                var now = DateTimeOffset.UtcNow;
                var sortOrder = await GetInitialLocalSortOrderAsync(local, userKey, section, cancellationToken);
                var today = await TodayAsync(cancellationToken);
                var cleanTitle = ZalgoSanitizer.SanitizeAndTrim(title);
                BoardItem item = section switch
                {
                    BoardSection.Habit => new HabitItem
                    {
                        Id = id,
                        Title = cleanTitle,
                        CreatedAtUtc = now,
                        SortOrder = sortOrder,
                        HabitPeriodStart = HabitResetSchedule.PeriodStartFor(today, HabitResetPeriod.Daily)
                    },
                    BoardSection.Daily => new DailyItem
                    {
                        Id = id,
                        Title = cleanTitle,
                        CreatedAtUtc = now,
                        SortOrder = sortOrder
                    },
                    _ => new TodoItem
                    {
                        Id = id,
                        Title = cleanTitle,
                        CreatedAtUtc = now,
                        SortOrder = sortOrder
                    }
                };
                CreateOutboxPayload payload = new(section, item.Title, id);
                await local.ApplyItemMutationAsync(
                    BoardLocalRow.FromModel(userKey, item, true),
                    deleteItem: false,
                    BuildOutboxEntry(userKey, BoardOutboxOperationKind.Create, payload),
                    cancellationToken);
                return item;
            },
            cancellationToken);

    public Task<BoardItem?> RenameItemAsync(BoardSection section, Guid itemId, string title,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) => await UpdateRowAsync(
                local,
                userKey,
                new RowUpdateOp(itemId, null, BoardOutboxOperationKind.Rename, (row, expected) => new RenameOutboxPayload(section, itemId, row.Title, expected)),
                row =>
                {
                    row.Title = ZalgoSanitizer.SanitizeAndTrim(title);
                    return Task.CompletedTask;
                },
                cancellationToken),
            cancellationToken);

    public Task<bool> DeleteItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) =>
            {
                if (await TryCoalesceDeletePendingCreateAsync(local, userKey, itemId, cancellationToken))
                {
                    return true;
                }

                return await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, null, BoardOutboxOperationKind.Delete, (row, expected) => new SectionItemOutboxPayload(section, itemId, expected)),
                    row =>
                    {
                        row.IsArchived = true;
                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    deleteAfterSave: true) is not null;
            },
            cancellationToken);

    public Task<BoardItem?> ArchiveItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) => await UpdateRowAsync(
                local,
                userKey,
                new RowUpdateOp(itemId, null, BoardOutboxOperationKind.Archive, (row, expected) => new SectionItemOutboxPayload(section, itemId, expected)),
                row =>
                {
                    row.IsArchived = true;
                    row.ServerUpdatedAtUtc = DateTimeOffset.UtcNow;
                    return Task.CompletedTask;
                },
                cancellationToken),
            cancellationToken);

    public Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) => await UpdateRowAsync(
                local,
                userKey,
                new RowUpdateOp(itemId, null, BoardOutboxOperationKind.Unarchive, (row, expected) => new SectionItemOutboxPayload(section, itemId, expected)),
                row =>
                {
                    row.IsArchived = false;
                    row.ServerUpdatedAtUtc = DateTimeOffset.UtcNow;
                    return Task.CompletedTask;
                },
                cancellationToken),
            cancellationToken);

    public Task<BoardItem?> MoveItemAsync(BoardSection section, BoardSection targetSection, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) =>
            {
                var today = await TodayAsync(cancellationToken);
                return await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, section, BoardOutboxOperationKind.Move,
                        (_, expected) => new MoveOutboxPayload(section, targetSection, itemId, expected)),
                    row =>
                    {
                        if (row.Section != targetSection)
                        {
                            row.ChangeSection(targetSection, today);
                        }

                        row.ServerUpdatedAtUtc = DateTimeOffset.UtcNow;
                        return Task.CompletedTask;
                    },
                    cancellationToken);
            },
            cancellationToken);

    public async Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await users.GetUserKeyAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(userKey))
            {
                try
                {
                    userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
                }
                catch
                {
                    userKey = null;
                }
            }

            if (string.IsNullOrWhiteSpace(userKey))
            {
                return EmptySnapshot();
            }

            var today = await TodayAsync(cancellationToken);
            var items = (await store.ListItemsAsync(userKey, includeArchived: true, cancellationToken))
                .Where(x => x.IsArchived)
                .ToList();

            var (habits, dailies, todos) = OrderRows(items, today);
            return new(habits, dailies, todos);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<BoardItem?> ToggleItemAsync(BoardSection section, Guid itemId,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) =>
            {
                var today = await TodayAsync(cancellationToken);
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, null, BoardOutboxOperationKind.Toggle, (row, expected) => new SectionItemOutboxPayload(section, itemId, expected)),
                    row =>
                    {
                        ApplyLocalToggle(row, today);
                        return Task.CompletedTask;
                    },
                    cancellationToken);

                if (result != null && ResolveToggleActivityEvent(result, today) is { } evt)
                {
                    await AppendLocalActivityAsync(evt, itemId, result.Title, cancellationToken);
                }

                return result;
            },
            cancellationToken);

    private static ActivityEventType? ResolveToggleActivityEvent(BoardItem result, DateOnly today) =>
        result switch
        {
            DailyItem daily => daily.DailyLastCompletedOn == today ? ActivityEventType.DailyComplete : ActivityEventType.DailyUncomplete,
            TodoItem todo => todo.IsCompleted ? ActivityEventType.TodoComplete : ActivityEventType.TodoUncomplete,
            _ => null
        };

    public async Task<DailyItem?> CompleteDailyAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(cancellationToken);
        return await MutateWithSyncAsync<DailyItem?>(
            async (local, userKey) =>
            {
                // The toggle clears a postponement or skip and writes today's check, which is what
                // the reminder's Done action does. The guard keeps a second Done from reopening the daily.
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Daily, BoardOutboxOperationKind.Toggle, (row, expected) => new SectionItemOutboxPayload(BoardSection.Daily, itemId, expected)),
                    row =>
                    {
                        ApplyLocalToggle(row, today);
                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    row => !DailySchedule.IsCompletedForToday(row.DailyLastCompletedOn, row.IsCompleted, today));

                if (result != null)
                {
                    await AppendLocalActivityAsync(ActivityEventType.DailyComplete, itemId, result.Title, cancellationToken);
                }

                return result as DailyItem;
            },
            cancellationToken);
    }

    public async Task<DailyItem?> CompleteDailyForDateAsync(Guid itemId, DateOnly completedOn,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(cancellationToken);
        return await MutateWithSyncAsync<DailyItem?>(
            async (local, userKey) =>
            {
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Daily, BoardOutboxOperationKind.CompleteDailyForDate, (row, expected) => new CompleteDailyOutboxPayload(itemId, completedOn, expected)),
                    row =>
                    {
                        if (row.DailyLastCompletedOn != today)
                        {
                            row.DailyLastCompletedOn = completedOn;
                            row.IsCompleted = false;
                        }

                        row.Counter = Math.Max(1, row.Counter + 1);
                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    row => CanCompleteDailyForDate(row, completedOn, today));

                if (result != null)
                {
                    await AppendLocalActivityAsync(ActivityEventType.DailyComplete, itemId, result.Title, cancellationToken,
                        DailyStreakCalculator.BackdatedDailyEventOccurredAt(completedOn));
                }

                return result as DailyItem;
            },
            cancellationToken);
    }

    public async Task<DailyItem?> SkipDailyForDateAsync(Guid itemId, DateOnly skippedOn,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(cancellationToken);
        return await MutateWithSyncAsync<DailyItem?>(
            async (local, userKey) =>
            {
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Daily, BoardOutboxOperationKind.SkipDailyForDate, (row, expected) => new SkipDailyOutboxPayload(itemId, skippedOn, expected)),
                    row =>
                    {
                        row.IsCompleted = false;
                        if (skippedOn == today)
                        {
                            row.DailySkippedOn = today;
                        }

                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    row => CanSkipForDate(row, skippedOn, today));

                if (result != null)
                {
                    await AppendLocalActivityAsync(ActivityEventType.DailySkip, itemId, result.Title, cancellationToken,
                        skippedOn == today ? null : DailyStreakCalculator.BackdatedDailyEventOccurredAt(skippedOn));
                }

                return result as DailyItem;
            },
            cancellationToken);
    }

    private static bool CanCompleteDailyForDate(BoardLocalRow row, DateOnly completedOn, DateOnly today) =>
        DailySchedule.CanCompleteForDate(row.DailyLastCompletedOn, completedOn, today);

    private static bool CanSkipForDate(BoardLocalRow row, DateOnly skippedOn, DateOnly today) =>
        skippedOn <= today
        && !DailySchedule.IsCompletedForToday(row.DailyLastCompletedOn, row.IsCompleted, today);

    public async Task<DailyItem?> PostponeDailyAsync(Guid itemId, DateOnly until,
        CancellationToken cancellationToken = default)
    {
        var today = await TodayAsync(cancellationToken);
        return await MutateWithSyncAsync<DailyItem?>(
            async (local, userKey) =>
            {
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Daily, BoardOutboxOperationKind.PostponeDaily, (row, expected) => new PostponeDailyOutboxPayload(itemId, until, expected)),
                    row =>
                    {
                        var from = row.DailyPostponedUntil == today
                            ? row.DailyPostponedFrom ?? today.AddDays(-1)
                            : today;
                        row.DailyPostponedFrom = from;
                        row.DailyPostponedUntil = until;
                        row.IsCompleted = false;
                        return Task.CompletedTask;
                    },
                    cancellationToken,
                    row => CanPostponeDaily(row, today, until));

                if (result != null)
                {
                    await AppendLocalActivityAsync(ActivityEventType.DailySkip, itemId, result.Title, cancellationToken);
                }

                return result as DailyItem;
            },
            cancellationToken);
    }

    private static bool CanPostponeDaily(BoardLocalRow row, DateOnly today, DateOnly until) =>
        until == today.AddDays(1)
        && !DailySchedule.IsCompletedForToday(row.DailyLastCompletedOn, row.IsCompleted, today)
        && row.ToModel() is DailyItem daily
        && DailySchedule.IsDueOnDate(daily, today);

    public Task<HabitItem?> IncrementHabitPlusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync<HabitItem?>(
            async (local, userKey) =>
            {
                var today = await TodayAsync(cancellationToken);
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Habit, BoardOutboxOperationKind.HabitIncrement, (row, expected) => new ItemIdOutboxPayload(itemId, expected)),
                    row =>
                    {
                        EnsureLocalHabitPeriodCurrent(row, today);
                        if (row.TrackPlus)
                        {
                            row.Counter++;
                        }

                        return Task.CompletedTask;
                    },
                    cancellationToken);

                if (result is HabitItem { TrackPlus: true })
                {
                    await AppendLocalActivityAsync(ActivityEventType.HabitPlus, itemId, result.Title, cancellationToken);
                }

                return result as HabitItem;
            },
            cancellationToken);

    public Task<HabitItem?> IncrementHabitMinusAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync<HabitItem?>(
            async (local, userKey) =>
            {
                var today = await TodayAsync(cancellationToken);
                var result = await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Habit, BoardOutboxOperationKind.HabitDecrement, (row, expected) => new ItemIdOutboxPayload(itemId, expected)),
                    row =>
                    {
                        EnsureLocalHabitPeriodCurrent(row, today);
                        if (row.TrackMinus)
                        {
                            row.NegativeCounter++;
                        }

                        return Task.CompletedTask;
                    },
                    cancellationToken);

                if (result is HabitItem { TrackMinus: true })
                {
                    await AppendLocalActivityAsync(ActivityEventType.HabitMinus, itemId, result.Title, cancellationToken);
                }

                return result as HabitItem;
            },
            cancellationToken);

    private readonly record struct RowUpdateOp(
        Guid ItemId,
        BoardSection? Section,
        BoardOutboxOperationKind Kind,
        Func<BoardLocalRow, DateTimeOffset?, object> PayloadFactory);

    /// <summary>Kinds where the latest payload fully replaces earlier pending edits of the same item.</summary>
    private static readonly HashSet<BoardOutboxOperationKind> CoalescibleEditKinds =
    [
        BoardOutboxOperationKind.Rename,
        BoardOutboxOperationKind.UpdateHabit,
        BoardOutboxOperationKind.UpdateTodo,
        BoardOutboxOperationKind.UpdateDaily
    ];

    private async Task<BoardItem?> UpdateRowAsync(
        IBoardLocalStore local,
        string userKey,
        RowUpdateOp op,
        Func<BoardLocalRow, Task> mutate,
        CancellationToken cancellationToken,
        Func<BoardLocalRow, bool>? canMutate = null,
        bool deleteAfterSave = false)
    {
        var row = await local.FindItemAsync(userKey, op.ItemId, cancellationToken);
        if (row is null || (op.Section is not null && row.Section != op.Section))
        {
            return null;
        }

        if (canMutate is not null && !canMutate(row))
        {
            return null;
        }

        var expected = row.ServerUpdatedAtUtc;
        // Capture the row before the edit so a conflict can merge field by field
        // instead of letting one side overwrite the other wholesale.
        var baseRow = row.Clone();
        await mutate(row);
        var collateral = await CollectSortOrderRebalanceAsync(local, userKey, row, baseRow, op.Kind, cancellationToken);
        var entry = BuildOutboxEntry(userKey, op.Kind, op.PayloadFactory(row, expected), baseRow);
        var (coalesced, superseded) = await PrepareCoalescedOutboxEntryAsync(local, userKey, entry, cancellationToken);

        if (collateral.Count == 0)
        {
            await local.ApplyItemMutationAsync(row, deleteAfterSave, coalesced, cancellationToken);
        }
        else
        {
            // Other rows in the section moved too. Drop the cached ordering and write
            // them together with the edited row so a crash cannot split the batch.
            _cachedSnapshot = null;
            await local.ApplyItemMutationBatchAsync([row, .. collateral], coalesced, cancellationToken);
        }

        // Superseded edits are removed after the new row and operation commit. A
        // crash in between leaves a harmless duplicate, never a missing edit.
        foreach (var operationId in superseded)
        {
            await local.DeleteOutboxAsync(operationId, cancellationToken);
        }

        return row.ToModel();
    }

    /// <summary>
    ///     Replaces queued edits of the same item with one operation carrying the latest state.
    ///     The oldest pre-edit snapshot stays as the merge base so a 409 compares against the
    ///     server, not against an intermediate local edit.
    /// </summary>
    private async Task<(BoardOutboxEntry Entry, List<Guid> Superseded)> PrepareCoalescedOutboxEntryAsync(
        IBoardLocalStore local,
        string userKey,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken)
    {
        if (!CoalescibleEditKinds.Contains(entry.Kind))
        {
            return (entry, []);
        }

        var itemId = BoardOutboxReferencedIds.ExtractItemId(entry.Kind, entry.PayloadJson);
        if (itemId is null)
        {
            return (entry, []);
        }

        var pending = await local.ListOutboxAsync(userKey, cancellationToken);
        var superseded = pending
            .Where(o => o.Kind == entry.Kind
                && o.AttemptCount == 0
                && !_inFlightOutboxOperations.Contains(o.OperationId)
                && BoardOutboxReferencedIds.ExtractItemId(o.Kind, o.PayloadJson) == itemId)
            .ToList();
        if (superseded.Count == 0)
        {
            return (entry, []);
        }

        var baseJson = superseded
            .OrderBy(o => o.CreatedAtUtc)
            .Select(o => o.BaseItemJson)
            .FirstOrDefault(x => !string.IsNullOrEmpty(x));
        if (!string.IsNullOrEmpty(baseJson))
        {
            entry.BaseItemJson = baseJson;
        }

        return (entry, [.. superseded.Select(o => o.OperationId)]);
    }

    private static void HandleSortOrderUpdate(BoardLocalRow row, double? sortOrder)
    {
        if (sortOrder.HasValue)
        {
            row.SortOrder = sortOrder.Value;
        }
    }

    public Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) =>
            {
                var today = await TodayAsync(cancellationToken);
                return await UpdateRowAsync(
                    local,
                    userKey,
                    new RowUpdateOp(itemId, BoardSection.Habit, BoardOutboxOperationKind.UpdateHabit, (row, expected) => new UpdateHabitOutboxPayload(
                        itemId,
                        row.Title,
                        row.Notes,
                        row.Tags,
                        row.TrackPlus,
                        row.TrackMinus,
                        row.ResetPeriod,
                        row.Counter,
                        row.NegativeCounter,
                        row.ChecklistJson,
                        expected,
                        row.SortOrder,
                        row.TargetCount,
                        HabitSchedule.Normalize(args.Weekdays),
                        row.Priority)),
                    async row =>
                    {
                        row.Title = ZalgoSanitizer.SanitizeAndTrim(args.Title);
                        row.Notes = string.IsNullOrWhiteSpace(args.Notes) ? null : ZalgoSanitizer.SanitizeAndTrim(args.Notes);
                        row.Tags = CanonicalTags(args.Tags);
                        row.Priority = BoardPriorityRules.Normalize(args.Priority);
                        row.TrackPlus = args.TrackPlus;
                        row.TrackMinus = args.TrackMinus;
                        row.ResetPeriod = args.ResetPeriod;
                        row.Counter = args.Counter;
                        row.NegativeCounter = args.NegativeCounter;
                        row.TargetCount = HabitGoal.Normalize(args.TargetCount);
                        row.HabitWeekdays = HabitSchedule.Normalize(args.Weekdays);
                        row.HabitPeriodStart = HabitResetSchedule.PeriodStartFor(today, args.ResetPeriod);
                        row.ChecklistJson = DailyChecklistJson.Normalize(args.ChecklistJson);
                        HandleSortOrderUpdate(row, args.SortOrder);
                    },
                    cancellationToken);
            },
            cancellationToken);

    public Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) => await UpdateRowAsync(
                local,
                userKey,
                new RowUpdateOp(itemId, BoardSection.Todo, BoardOutboxOperationKind.UpdateTodo, (row, expected) => new UpdateTodoOutboxPayload(
                    itemId,
                    row.Title,
                    row.Notes,
                    row.Tags,
                    row.ChecklistJson,
                    row.TodoDueDate,
                    expected,
                    row.SortOrder,
                    row.TodoRepeat,
                    row.TodoRepeatInterval,
                    row.TodoRepeatEndDate,
                    row.TodoRepeatAnchorDay,
                    row.Priority)),
                async row =>
                {
                    row.Title = ZalgoSanitizer.SanitizeAndTrim(args.Title);
                    row.Notes = string.IsNullOrWhiteSpace(args.Notes) ? null : ZalgoSanitizer.SanitizeAndTrim(args.Notes);
                    row.Tags = CanonicalTags(args.Tags);
                    row.Priority = BoardPriorityRules.Normalize(args.Priority);
                    row.ChecklistJson = DailyChecklistJson.Normalize(args.ChecklistJson);
                    row.TodoDueDate = args.DueDate;
                    row.TodoRepeat = TodoRepeatSchedule.EffectiveRepeat(args.Repeat, args.DueDate);
                    row.TodoRepeatInterval = TodoRepeatSchedule.NormalizeInterval(args.RepeatInterval);
                    row.TodoRepeatAnchorDay = row.TodoRepeat == TodoRepeatType.None
                        ? null
                        : TodoRepeatSchedule.NormalizeAnchorDay(args.RepeatAnchorDay);
                    row.TodoRepeatEndDate = row.TodoRepeat == TodoRepeatType.None ? null : args.RepeatEndDate;
                    HandleSortOrderUpdate(row, args.SortOrder);
                },
                cancellationToken),
            cancellationToken);

    public Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default) =>
        MutateWithSyncAsync(
            async (local, userKey) => await UpdateRowAsync(
                local,
                userKey,
                new RowUpdateOp(itemId, BoardSection.Daily, BoardOutboxOperationKind.UpdateDaily, (row, expected) => new UpdateDailyOutboxPayload(
                    itemId,
                    row.Title,
                    row.Notes,
                    row.Tags,
                    args.StartDate,
                    args.Repeat,
                    Math.Max(1, Math.Min(999, args.RepeatInterval)),
                    row.ChecklistJson,
                    args.Counter,
                    expected,
                    row.SortOrder,
                    DailyWeekdays.Normalize(args.Weekdays),
                    row.Priority)),
                async row =>
                {
                    row.Title = ZalgoSanitizer.SanitizeAndTrim(args.Title);
                    row.Notes = string.IsNullOrWhiteSpace(args.Notes) ? null : ZalgoSanitizer.SanitizeAndTrim(args.Notes);
                    row.Tags = CanonicalTags(args.Tags);
                    row.Priority = BoardPriorityRules.Normalize(args.Priority);
                    row.DailyStartDate = args.StartDate;
                    row.DailyRepeat = args.Repeat;
                    row.DailyRepeatInterval = Math.Max(1, Math.Min(999, args.RepeatInterval));
                    row.DailyWeekdays = DailyWeekdays.Normalize(args.Weekdays);
                    row.ChecklistJson = DailyChecklistJson.Normalize(args.ChecklistJson);
                    row.Counter = args.Counter;
                    HandleSortOrderUpdate(row, args.SortOrder);
                },
                cancellationToken),
            cancellationToken);

    private static string? CanonicalTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var canonical = Models.BoardTagUtil.Canonicalize(ZalgoSanitizer.SanitizeAndTrim(raw));
        if (string.IsNullOrWhiteSpace(canonical))
        {
            return null;
        }

        if (canonical.Length > Models.BoardTagUtil.MaxTagsLength)
        {
            throw new InvalidOperationException($"Tags exceed {Models.BoardTagUtil.MaxTagsLength} chars.");
        }

        return canonical;
    }

    private static async Task<double> GetInitialLocalSortOrderAsync(
        IBoardLocalStore local,
        string userKey,
        BoardSection section,
        CancellationToken cancellationToken)
    {
        var items = await local.ListItemsAsync(userKey, includeArchived: true, cancellationToken);
        double? min = null;
        foreach (var item in items)
        {
            if (item.Section != section)
            {
                continue;
            }

            if (min is null || (item.SortOrder ?? double.MaxValue) < min)
            {
                min = item.SortOrder;
            }
        }

        return BoardItemReorder.SortOrderForNewItem(min);
    }

    /// <summary>
    ///     Returns the other rows whose order must change to clear a sort-order collision.
    ///     They are written in the same transaction as the edited row and its outbox entry.
    /// </summary>
    private static async Task<List<BoardLocalRow>> CollectSortOrderRebalanceAsync(
        IBoardLocalStore local,
        string userKey,
        BoardLocalRow row,
        BoardLocalRow baseRow,
        BoardOutboxOperationKind kind,
        CancellationToken cancellationToken)
    {
        if (kind is not (BoardOutboxOperationKind.UpdateHabit
                or BoardOutboxOperationKind.UpdateTodo
                or BoardOutboxOperationKind.UpdateDaily)
            || NullableDoubleEquals(row.SortOrder, baseRow.SortOrder)
            || row.SortOrder is not { } sortOrder)
        {
            return [];
        }

        var sectionItems = (await local.ListItemsAsync(userKey, includeArchived: false, cancellationToken))
            .Where(x => x.Section == row.Section)
            .OrderBy(x => x.SortOrder ?? double.MaxValue)
            .ThenBy(x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue)
            .ThenBy(x => x.Id)
            .ToList();

        if (!sectionItems.Any(x => x.Id != row.Id && Math.Abs((x.SortOrder ?? 0.0) - sortOrder) < 1e-9))
        {
            return [];
        }

        List<BoardLocalRow> changed = [];
        var seq = 1.0;
        foreach (var item in sectionItems)
        {
            var previous = item.SortOrder;
            item.SortOrder = seq;
            seq += 1.0;

            if (item.Id == row.Id)
            {
                row.SortOrder = item.SortOrder;
            }
            else if (!NullableDoubleEquals(item.SortOrder, previous))
            {
                changed.Add(item);
            }
        }

        return changed;
    }

    private async Task AppendLocalActivityAsync(ActivityEventType type, Guid? boardItemId, string? titleSnapshot, CancellationToken cancellationToken, DateTimeOffset? occurredAtUtc = null)
    {
        try
        {
            var storeService = services.GetService<IActivityEventStore>();
            var clock = services.GetService<IClock>();
            if (storeService == null || clock == null)
            {
                return;
            }

            var rec = new UserActivityEventRecord(occurredAtUtc ?? clock.UtcNow, type, boardItemId, null, titleSnapshot);
            await storeService.AppendAsync(rec, cancellationToken);
        }
        catch
        {
            // Best-effort local activity log for offline stats
        }
    }

    private async Task<T> MutateAsync<T>(Func<IBoardLocalStore, string, Task<T>> action, CancellationToken cancellationToken)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken)
                ?? throw new InvalidOperationException("Sign in to change your board.");

            await EnsureUserScopeAsync(userKey, cancellationToken);
            var result = await action(store, userKey);
            UpdateCachedSnapshotAfterMutation(result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T> MutateWithSyncAsync<T>(Func<IBoardLocalStore, string, Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            var result = await MutateAsync(action, cancellationToken);
            if (result is BoardItem bi)
            {
                InvalidateStatsCache(bi);
            }
            else if (result is not null)
            {
                InvalidateStatsCache();
            }

            try
            {
                Mutated?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                // Mutation event subscribers are best effort.
            }

            return result;
        }
        finally
        {
            RequestSyncSoon();
        }
    }

    private void InvalidateStatsCache(BoardItem? item = null)
    {
        try
        {
            remote.InvalidateStreaksCache();
            var stats = services.GetService<IActivityStatisticsReader>();
            if (stats != null)
            {
                if (item != null)
                {
                    stats.InvalidateForItem(item);
                }
                else
                {
                    stats.InvalidateCache();
                }
            }

            var offline = services.GetService<OfflineActivityStatisticsProvider>();
            if (offline != null)
            {
                if (item != null)
                {
                    offline.InvalidateForTags(BoardTagUtil.ParseTags(item.Tags));
                }
                else
                {
                    offline.InvalidateForTags(null);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogTrace(ex, "Could not invalidate stats cache.");
        }
    }

    private void RequestSyncSoon()
    {
        try
        {
            services.GetService<IBoardSyncRequestor>()?.RequestSync();
        }
        catch (Exception ex)
        {
            logger.LogTrace(ex, "Could not request board sync.");
        }
    }
}
