using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Board.Local;

namespace App.Shared.RCL.Services;

public sealed class UndoableBoardDataService : IBoardDataService
{
    private readonly IBoardDataService _inner;
    private readonly IUndoService _undoService;

    public UndoableBoardDataService(IBoardDataService inner, IUndoService undoService)
    {
        _inner = inner;
        _undoService = undoService;
        _undoService.AttachReplayHandler(ReplayAsync);
    }

    public Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetSnapshotAsync(cancellationToken);
    }

    public bool TryGetCachedSnapshot(out BoardSnapshot? snapshot)
    {
        return _inner.TryGetCachedSnapshot(out snapshot);
    }

    public Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        return _inner.GetItemAsync(itemId, cancellationToken);
    }

    public Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetStreakMapAsync(cancellationToken);
    }

    public Task<int> GetPendingOutboxCountAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetPendingOutboxCountAsync(cancellationToken);
    }

    public Task<IReadOnlyList<BoardOutboxEntry>> GetPendingOutboxAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetPendingOutboxAsync(cancellationToken);
    }

    public async Task<BoardItem?> ArchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.ArchiveItemAsync(section, itemId, cancellationToken);
        }

        var result = await _inner.ArchiveItemAsync(section, itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Archive \"{item.Title}\"",
                async () =>
                {
                    await _inner.UnarchiveItemAsync(section, itemId, CancellationToken.None);
                },
                async () =>
                {
                    await _inner.ArchiveItemAsync(section, itemId, CancellationToken.None);
                },
                [ItemKey(itemId)],
                new UndoReplayTarget(itemId, section, item, result));
        }
        return result;
    }

    public async Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindAnyItemAsync(itemId, cancellationToken);
        var result = await _inner.UnarchiveItemAsync(section, itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            if (item is not null)
            {
                RegisterReplayUndo(
                    $"Unarchive \"{result.Title}\"",
                    async () =>
                    {
                        await _inner.ArchiveItemAsync(section, itemId, CancellationToken.None);
                    },
                    async () =>
                    {
                        await _inner.UnarchiveItemAsync(section, itemId, CancellationToken.None);
                    },
                    [ItemKey(itemId)],
                    new UndoReplayTarget(itemId, section, item, result));
            }
            else
            {
                _undoService.RegisterUndo($"Unarchive \"{result.Title}\"", async () =>
                {
                    await _inner.ArchiveItemAsync(section, itemId, CancellationToken.None);
                }, async () =>
                {
                    await _inner.UnarchiveItemAsync(section, itemId, CancellationToken.None);
                }, [ItemKey(itemId)]);
            }
        }
        return result;
    }

    public async Task<BoardItem?> MoveItemAsync(BoardSection section, BoardSection targetSection, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        var result = await _inner.MoveItemAsync(section, targetSection, itemId, cancellationToken);
        if (result is not null && item is not null && section != targetSection && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Move \"{item.Title}\" to {SectionName(targetSection)}",
                async () =>
                {
                    await MoveBackAsync(targetSection, section, itemId);
                    await RestoreSectionFieldsAsync(item);
                },
                async () =>
                {
                    await _inner.MoveItemAsync(section, targetSection, itemId, CancellationToken.None);
                    await RestoreSectionFieldsAsync(result);
                },
                [ItemKey(itemId)],
                new UndoReplayTarget(itemId, section, item, result));
        }
        return result;
    }

    private Task<BoardItem?> MoveBackAsync(BoardSection fromSection, BoardSection toSection, Guid itemId) =>
        _inner.MoveItemAsync(fromSection, toSection, itemId, CancellationToken.None);

    public async Task<int> DeleteItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        var existingById = await LookupItemsByIdAsync(items.Select(i => i.Id), cancellationToken);
        var deleted = await _inner.DeleteItemsAsync(items, cancellationToken);
        if (deleted > 0 && !_undoService.IsUndoing)
        {
            foreach (var itemRef in items)
            {
                if (!existingById.TryGetValue(itemRef.Id, out var item))
                {
                    continue;
                }

                RegisterReplayUndo(
                    $"Delete \"{item.Title}\"",
                    () => RestoreDeletedItemAsync(item),
                    async () => await _inner.DeleteItemAsync(itemRef.Section, itemRef.Id, CancellationToken.None),
                    [ItemKey(item.Id)],
                    new UndoReplayTarget(itemRef.Id, itemRef.Section, item, null));
            }
        }

        return deleted;
    }

    public async Task<IReadOnlyList<BoardItem>> ArchiveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var existingById = await LookupItemsByIdAsync(items.Select(i => i.Id), cancellationToken);
        var results = await _inner.ArchiveItemsAsync(items, cancellationToken);
        if (results.Count > 0 && !_undoService.IsUndoing)
        {
            foreach (var updated in results)
            {
                if (!existingById.TryGetValue(updated.Id, out var item))
                {
                    continue;
                }

                RegisterReplayUndo(
                    $"Archive \"{item.Title}\"",
                    async () => await _inner.UnarchiveItemAsync(item.Section, item.Id, CancellationToken.None),
                    async () => await _inner.ArchiveItemAsync(item.Section, item.Id, CancellationToken.None),
                    [ItemKey(item.Id)],
                    new UndoReplayTarget(item.Id, item.Section, item, updated));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<BoardItem>> MoveItemsAsync(
        IReadOnlyList<BulkItemRef> items,
        BoardSection targetSection,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var existingById = await LookupItemsByIdAsync(items.Select(i => i.Id), cancellationToken);
        var results = await _inner.MoveItemsAsync(items, targetSection, cancellationToken);
        if (results.Count > 0 && !_undoService.IsUndoing)
        {
            foreach (var updated in results)
            {
                if (!existingById.TryGetValue(updated.Id, out var item) || item.Section == targetSection)
                {
                    continue;
                }

                RegisterReplayUndo(
                    $"Move \"{item.Title}\" to {SectionName(targetSection)}",
                    async () =>
                    {
                        await MoveBackAsync(targetSection, item.Section, item.Id);
                        await RestoreSectionFieldsAsync(item);
                    },
                    async () =>
                    {
                        await _inner.MoveItemAsync(item.Section, targetSection, item.Id, CancellationToken.None);
                        await RestoreSectionFieldsAsync(updated);
                    },
                    [ItemKey(item.Id)],
                    new UndoReplayTarget(item.Id, item.Section, item, updated));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<BoardItem>> BulkUpdateTagsAsync(
        IReadOnlyList<BulkItemTagUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        if (updates.Count == 0)
        {
            return [];
        }

        var existingById = await LookupItemsByIdAsync(updates.Select(u => u.ItemId), cancellationToken);
        var results = await _inner.BulkUpdateTagsAsync(updates, cancellationToken);
        if (results.Count > 0 && !_undoService.IsUndoing)
        {
            foreach (var updated in results)
            {
                if (!existingById.TryGetValue(updated.Id, out var before))
                {
                    continue;
                }

                RegisterTagEditUndo(before, updated);
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<BoardItem>> BulkUpdateTodoDueDatesAsync(
        IReadOnlyList<TodoItem> items,
        DateOnly? dueDate,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var beforeById = items.ToDictionary(i => i.Id);
        var results = await _inner.BulkUpdateTodoDueDatesAsync(items, dueDate, cancellationToken);
        if (results.Count > 0 && !_undoService.IsUndoing)
        {
            foreach (var updated in results)
            {
                if (updated is not TodoItem after || !beforeById.TryGetValue(updated.Id, out var before))
                {
                    continue;
                }

                var args = UpdateTodoArgs.From(after);
                var diff = DiffTodo(before, args);
                if (diff.Count > 0)
                {
                    RegisterReplayUndo(
                        $"Edit \"{before.Title}\"",
                        () => UndoTodoEditAsync(before.Id, diff),
                        async () => await _inner.UpdateTodoAsync(before.Id, args, CancellationToken.None),
                        [.. diff.Keys.Select(k => $"item:{before.Id:N}:{k}")],
                        new UndoReplayTarget(before.Id, BoardSection.Todo, before, after));
                }
            }
        }

        return results;
    }

    private void RegisterTagEditUndo(BoardItem before, BoardItem after)
    {
        switch (before)
        {
            case HabitItem habit when after is HabitItem updatedHabit:
                var hArgs = UpdateHabitArgs.From(updatedHabit);
                var hDiff = DiffHabit(habit, hArgs);
                if (hDiff.Count > 0)
                {
                    RegisterReplayUndo(
                        $"Edit \"{before.Title}\"",
                        () => UndoHabitEditAsync(before.Id, hDiff),
                        async () => await _inner.UpdateHabitAsync(before.Id, hArgs, CancellationToken.None),
                        [.. hDiff.Keys.Select(k => $"item:{before.Id:N}:{k}")],
                        new UndoReplayTarget(before.Id, BoardSection.Habit, before, after));
                }

                break;
            case DailyItem daily when after is DailyItem updatedDaily:
                var dArgs = UpdateDailyArgs.From(updatedDaily);
                var dDiff = DiffDaily(daily, dArgs);
                if (dDiff.Count > 0)
                {
                    RegisterReplayUndo(
                        $"Edit \"{before.Title}\"",
                        () => UndoDailyEditAsync(before.Id, dDiff),
                        async () => await _inner.UpdateDailyAsync(before.Id, dArgs, CancellationToken.None),
                        [.. dDiff.Keys.Select(k => $"item:{before.Id:N}:{k}")],
                        new UndoReplayTarget(before.Id, BoardSection.Daily, before, after));
                }

                break;
            case TodoItem todo when after is TodoItem updatedTodo:
                var tArgs = UpdateTodoArgs.From(updatedTodo);
                var tDiff = DiffTodo(todo, tArgs);
                if (tDiff.Count > 0)
                {
                    RegisterReplayUndo(
                        $"Edit \"{before.Title}\"",
                        () => UndoTodoEditAsync(before.Id, tDiff),
                        async () => await _inner.UpdateTodoAsync(before.Id, tArgs, CancellationToken.None),
                        [.. tDiff.Keys.Select(k => $"item:{before.Id:N}:{k}")],
                        new UndoReplayTarget(before.Id, BoardSection.Todo, before, after));
                }

                break;
        }
    }

    private async Task<Dictionary<Guid, BoardItem>> LookupItemsByIdAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken)
    {
        var wanted = ids.ToHashSet();
        if (wanted.Count == 0)
        {
            return [];
        }

        if (!_inner.TryGetCachedSnapshot(out var snapshot) || snapshot is null)
        {
            snapshot = await _inner.GetSnapshotAsync(cancellationToken);
        }

        var map = new Dictionary<Guid, BoardItem>(wanted.Count);
        foreach (var item in snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos)
                     .Where(item => wanted.Contains(item.Id)))
        {
            map[item.Id] = item;
        }

        return map;
    }

    private static string SectionName(BoardSection section) => section switch
    {
        BoardSection.Habit => Loc.Board["Habits"],
        BoardSection.Daily => Loc.Board["Dailies"],
        _ => Loc.Board["To-dos"]
    };

    public Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default)
    {
        return _inner.GetArchivedSnapshotAsync(cancellationToken);
    }

    public async Task<BoardItem> CreateItemAsync(BoardSection section, string title, Guid? itemId = null, CancellationToken cancellationToken = default)
    {
        var item = await _inner.CreateItemAsync(section, title, itemId, cancellationToken);
        if (!_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Add \"{item.Title}\"",
                async () =>
                {
                    await _inner.DeleteItemAsync(section, item.Id, CancellationToken.None);
                },
                async () =>
                {
                    await _inner.CreateItemAsync(section, item.Title, item.Id, CancellationToken.None);
                },
                [ItemKey(item.Id)],
                new UndoReplayTarget(item.Id, section, null, item));
        }
        return item;
    }

    public async Task<BoardItem?> RenameItemAsync(BoardSection section, Guid itemId, string title, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.RenameItemAsync(section, itemId, title, cancellationToken);
        }

        var oldTitle = item.Title;
        var result = await _inner.RenameItemAsync(section, itemId, title, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Rename \"{oldTitle}\" to \"{result.Title}\"",
                async () =>
                {
                    await _inner.RenameItemAsync(section, itemId, oldTitle, CancellationToken.None);
                },
                async () =>
                {
                    await _inner.RenameItemAsync(section, itemId, result.Title, CancellationToken.None);
                },
                [$"item:{itemId:N}:title"],
                new UndoReplayTarget(itemId, section, item, result));
        }
        return result;
    }

    public async Task<bool> DeleteItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.DeleteItemAsync(section, itemId, cancellationToken);
        }

        var success = await _inner.DeleteItemAsync(section, itemId, cancellationToken);
        if (success && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Delete \"{item.Title}\"",
                async () =>
                {
                    await RestoreDeletedItemAsync(item);
                },
                async () =>
                {
                    await _inner.DeleteItemAsync(section, itemId, CancellationToken.None);
                },
                [ItemKey(item.Id)],
                new UndoReplayTarget(itemId, section, item, null));
        }
        return success;
    }

    private async Task RestoreDeletedItemAsync(BoardItem item)
    {
        await _inner.CreateItemAsync(item.Section, item.Title, item.Id, CancellationToken.None);
        await RestoreSectionFieldsAsync(item);
    }

    private async Task RestoreSectionFieldsAsync(BoardItem item)
    {
        switch (item)
        {
            case HabitItem habit:
                await _inner.UpdateHabitAsync(
                    item.Id,
                    UpdateHabitArgs.From(habit),
                    CancellationToken.None);
                break;
            case DailyItem daily:
                await _inner.UpdateDailyAsync(
                    item.Id,
                    UpdateDailyArgs.From(daily),
                    CancellationToken.None);
                if (daily.IsCompleted)
                {
                    await _inner.ToggleItemAsync(BoardSection.Daily, item.Id, CancellationToken.None);
                }
                break;
            case TodoItem todo:
                await _inner.UpdateTodoAsync(
                    item.Id,
                    UpdateTodoArgs.From(todo),
                    CancellationToken.None);
                if (todo.IsCompleted)
                {
                    await _inner.ToggleItemAsync(BoardSection.Todo, item.Id, CancellationToken.None);
                }
                break;
        }
    }

    public async Task<BoardItem?> ToggleItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.ToggleItemAsync(section, itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            var completed = result switch
            {
                DailyItem daily => daily.IsCompleted,
                TodoItem todo => todo.IsCompleted,
                _ => false
            };
            var actionVerb = completed ? "Complete" : "Uncomplete";
            _undoService.RegisterUndo($"{actionVerb} \"{result.Title}\"", async () =>
            {
                await _inner.ToggleItemAsync(section, itemId, CancellationToken.None);
            }, async () =>
            {
                await _inner.ToggleItemAsync(section, itemId, CancellationToken.None);
            }, [$"item:{itemId:N}:completed"]);
        }
        return result;
    }

    public Task<DailyItem?> CompleteDailyAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        return _inner.CompleteDailyAsync(itemId, cancellationToken);
    }

    public Task<DailyItem?> CompleteDailyForDateAsync(Guid itemId, DateOnly completedOn, CancellationToken cancellationToken = default)
    {
        return _inner.CompleteDailyForDateAsync(itemId, completedOn, cancellationToken);
    }

    public Task<DailyItem?> SkipDailyForDateAsync(Guid itemId, DateOnly skippedOn, CancellationToken cancellationToken = default)
    {
        return _inner.SkipDailyForDateAsync(itemId, skippedOn, cancellationToken);
    }

    public Task<DailyItem?> PostponeDailyAsync(Guid itemId, DateOnly until, CancellationToken cancellationToken = default)
    {
        return _inner.PostponeDailyAsync(itemId, until, cancellationToken);
    }

    public async Task<HabitItem?> IncrementHabitPlusAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.IncrementHabitPlusAsync(itemId, cancellationToken);
        }

        var result = await _inner.IncrementHabitPlusAsync(itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Incremented \"{item.Title}\"",
                async () =>
                {
                    var current = await FindItemAsync(itemId, CancellationToken.None);
                    if (current is HabitItem habit)
                    {
                        await _inner.UpdateHabitAsync(
                            itemId,
                            UpdateHabitArgs.From(habit) with { Counter = Math.Max(0, habit.Counter - 1) },
                            CancellationToken.None);
                    }
                },
                async () =>
                {
                    await _inner.IncrementHabitPlusAsync(itemId, CancellationToken.None);
                },
                [$"item:{itemId:N}:counter"],
                new UndoReplayTarget(itemId, BoardSection.Habit, item, result));
        }
        return result;
    }

    public async Task<HabitItem?> IncrementHabitMinusAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.IncrementHabitMinusAsync(itemId, cancellationToken);
        }

        var result = await _inner.IncrementHabitMinusAsync(itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            RegisterReplayUndo(
                $"Decremented \"{item.Title}\"",
                async () =>
                {
                    var current = await FindItemAsync(itemId, CancellationToken.None);
                    if (current is HabitItem habit)
                    {
                        await _inner.UpdateHabitAsync(
                            itemId,
                            UpdateHabitArgs.From(habit) with { NegativeCounter = Math.Max(0, habit.NegativeCounter - 1) },
                            CancellationToken.None);
                    }
                },
                async () =>
                {
                    await _inner.IncrementHabitMinusAsync(itemId, CancellationToken.None);
                },
                [$"item:{itemId:N}:counter"],
                new UndoReplayTarget(itemId, BoardSection.Habit, item, result));
        }
        return result;
    }

    public async Task<BoardItem?> UpdateHabitAsync(
        Guid itemId,
        UpdateHabitArgs args,
        CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.UpdateHabitAsync(itemId, args, cancellationToken);
        }

        var result = await _inner.UpdateHabitAsync(itemId, args, cancellationToken);

        var diff = item is HabitItem habit ? DiffHabit(habit, args) : [];
        if (result is not null && !_undoService.IsUndoing && diff.Count > 0)
        {
            RegisterReplayUndo(
                $"Edit \"{item.Title}\"",
                () => UndoHabitEditAsync(itemId, diff),
                async () =>
                {
                    await _inner.UpdateHabitAsync(itemId, args, CancellationToken.None);
                },
                KeysFor(itemId, diff),
                new UndoReplayTarget(itemId, item.Section, item, result));
        }
        return result;
    }

    public async Task<BoardItem?> UpdateTodoAsync(
        Guid itemId,
        UpdateTodoArgs args,
        CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.UpdateTodoAsync(itemId, args, cancellationToken);
        }

        var result = await _inner.UpdateTodoAsync(itemId, args, cancellationToken);

        var diff = item is TodoItem todo ? DiffTodo(todo, args) : [];
        if (result is not null && !_undoService.IsUndoing && diff.Count > 0)
        {
            RegisterReplayUndo(
                $"Edit \"{item.Title}\"",
                () => UndoTodoEditAsync(itemId, diff),
                async () =>
                {
                    await _inner.UpdateTodoAsync(itemId, args, CancellationToken.None);
                },
                KeysFor(itemId, diff),
                new UndoReplayTarget(itemId, item.Section, item, result));
        }
        return result;
    }

    public async Task<BoardItem?> UpdateDailyAsync(
        Guid itemId,
        UpdateDailyArgs args,
        CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        if (item is null)
        {
            return await _inner.UpdateDailyAsync(itemId, args, cancellationToken);
        }

        var result = await _inner.UpdateDailyAsync(itemId, args, cancellationToken);

        var diff = item is DailyItem daily ? DiffDaily(daily, args) : [];
        if (result is not null && !_undoService.IsUndoing && diff.Count > 0)
        {
            RegisterReplayUndo(
                $"Edit \"{item.Title}\"",
                () => UndoDailyEditAsync(itemId, diff),
                async () =>
                {
                    await _inner.UpdateDailyAsync(itemId, args, CancellationToken.None);
                },
                KeysFor(itemId, diff),
                new UndoReplayTarget(itemId, item.Section, item, result));
        }
        return result;
    }

    private const string FieldTitle = "title";
    private const string FieldNotes = "notes";
    private const string FieldTags = "tags";
    private const string FieldPriority = "priority";
    private const string FieldTrackPlus = "trackplus";
    private const string FieldTrackMinus = "trackminus";
    private const string FieldResetPeriod = "resetperiod";
    private const string FieldTargetCount = "targetcount";
    private const string FieldDueDate = "duedate";
    private const string FieldStartDate = "startdate";
    private const string FieldRepeat = "repeat";
    private const string FieldInterval = "interval";
    private const string FieldRepeatAnchorDay = "repeatanchorday";
    private const string FieldRepeatEndDate = "repeatenddate";
    private const string FieldChecklist = "checklist";
    private const string FieldCounter = "counter";
    private const string FieldNegativeCounter = "negcounter";
    private const string FieldWeekdays = "weekdays";
    private const string ChecklistFieldPrefix = "checklist:";

    private static string ItemKey(Guid itemId) => $"item:{itemId:N}";

    private static T DiffCast<T>(object? value, T fallback) => value is T typed ? typed : fallback;

    private static List<string> KeysFor(Guid itemId, Dictionary<string, object?> diff)
    {
        var keys = new List<string>(diff.Count);
        foreach (var field in diff.Keys)
        {
            keys.Add($"{ItemKey(itemId)}:{field}");
        }
        return keys;
    }

    private static void AddCommonDiffs(
        Dictionary<string, object?> diff,
        BoardItem item,
        string title,
        string? notes,
        string? tags,
        BoardPriority priority)
    {
        if (!string.Equals(item.Title, title, StringComparison.Ordinal))
        {
            diff[FieldTitle] = item.Title;
        }
        if (!string.Equals(item.Notes, notes, StringComparison.Ordinal))
        {
            diff[FieldNotes] = item.Notes;
        }
        if (!string.Equals(item.Tags, tags, StringComparison.Ordinal))
        {
            diff[FieldTags] = item.Tags;
        }
        if (item.Priority != priority)
        {
            diff[FieldPriority] = item.Priority;
        }
    }

    private static Dictionary<string, object?> DiffHabit(HabitItem item, UpdateHabitArgs args)
    {
        var diff = new Dictionary<string, object?>();
        AddCommonDiffs(diff, item, args.Title, args.Notes, args.Tags, args.Priority);
        if (item.TrackPlus != args.TrackPlus)
        {
            diff[FieldTrackPlus] = item.TrackPlus;
        }
        if (item.TrackMinus != args.TrackMinus)
        {
            diff[FieldTrackMinus] = item.TrackMinus;
        }
        if (item.ResetPeriod != args.ResetPeriod)
        {
            diff[FieldResetPeriod] = item.ResetPeriod;
        }
        if (item.Counter != args.Counter)
        {
            diff[FieldCounter] = item.Counter;
        }
        if (item.NegativeCounter != args.NegativeCounter)
        {
            diff[FieldNegativeCounter] = item.NegativeCounter;
        }
        if (item.TargetCount != args.TargetCount)
        {
            diff[FieldTargetCount] = item.TargetCount;
        }
        if (HabitSchedule.Normalize(item.HabitWeekdays) != HabitSchedule.Normalize(args.Weekdays))
        {
            diff[FieldWeekdays] = item.HabitWeekdays;
        }
        DiffChecklist(diff, item.ChecklistJson, args.ChecklistJson);
        return diff;
    }

    private static Dictionary<string, object?> DiffTodo(TodoItem item, UpdateTodoArgs args)
    {
        var diff = new Dictionary<string, object?>();
        AddCommonDiffs(diff, item, args.Title, args.Notes, args.Tags, args.Priority);
        if (item.TodoDueDate != args.DueDate)
        {
            diff[FieldDueDate] = item.TodoDueDate;
        }
        if (item.TodoRepeat != args.Repeat)
        {
            diff[FieldRepeat] = item.TodoRepeat;
        }
        if (item.TodoRepeatInterval != args.RepeatInterval)
        {
            diff[FieldInterval] = item.TodoRepeatInterval;
        }
        if (item.TodoRepeatAnchorDay != args.RepeatAnchorDay)
        {
            diff[FieldRepeatAnchorDay] = item.TodoRepeatAnchorDay;
        }
        if (item.TodoRepeatEndDate != args.RepeatEndDate)
        {
            diff[FieldRepeatEndDate] = item.TodoRepeatEndDate;
        }
        DiffChecklist(diff, item.ChecklistJson, args.ChecklistJson);
        return diff;
    }

    private static Dictionary<string, object?> DiffDaily(DailyItem item, UpdateDailyArgs args)
    {
        var diff = new Dictionary<string, object?>();
        AddCommonDiffs(diff, item, args.Title, args.Notes, args.Tags, args.Priority);
        if (item.DailyStartDate != args.StartDate)
        {
            diff[FieldStartDate] = item.DailyStartDate;
        }
        if (item.DailyRepeat != args.Repeat)
        {
            diff[FieldRepeat] = item.DailyRepeat;
        }
        if (item.DailyRepeatInterval != args.RepeatInterval)
        {
            diff[FieldInterval] = item.DailyRepeatInterval;
        }
        if (item.DailyWeekdays != args.Weekdays)
        {
            diff[FieldWeekdays] = item.DailyWeekdays;
        }
        if (item.Counter != args.Counter)
        {
            diff[FieldCounter] = item.Counter;
        }
        DiffChecklist(diff, item.ChecklistJson, args.ChecklistJson);
        return diff;
    }

    /// <summary>
    ///     Records only the checklist lines whose done state changed. When the line ids differ,
    ///     lines added or removed, the whole field is treated as one change.
    /// </summary>
    private static void DiffChecklist(Dictionary<string, object?> diff, string? beforeJson, string? afterJson)
    {
        if (string.Equals(beforeJson ?? string.Empty, afterJson ?? string.Empty, StringComparison.Ordinal))
        {
            return;
        }

        var before = DailyChecklistJson.Parse(beforeJson);
        var after = DailyChecklistJson.Parse(afterJson);

        if (before.Count != after.Count || before.Any(b => !after.Any(a => a.Id == b.Id)))
        {
            diff[FieldChecklist] = beforeJson;
            return;
        }

        foreach (var beforeLine in before)
        {
            var afterLine = after.First(a => a.Id == beforeLine.Id);
            if (afterLine.IsDone != beforeLine.IsDone)
            {
                diff[$"{ChecklistFieldPrefix}{beforeLine.Id:N}"] = new ChecklistLineState(beforeLine.IsDone, beforeLine.DoneOn);
            }
        }
    }

    /// <summary>
    ///     Restores the check and the <c>DoneOn</c> day it carried. If the undo drops the day,
    ///     the cycle rollover in <see cref="BoardItemMapper" /> clears the restored check again.
    /// </summary>
    private readonly record struct ChecklistLineState(bool IsDone, DateOnly? DoneOn);

    private static string? ApplyChecklistDiff(string? currentJson, Dictionary<string, object?> diff)
    {
        if (diff.TryGetValue(FieldChecklist, out var whole))
        {
            return (string?)whole;
        }

        var lineKeys = diff.Keys.Where(k => k.StartsWith(ChecklistFieldPrefix, StringComparison.Ordinal)).ToList();
        if (lineKeys.Count == 0)
        {
            return currentJson;
        }

        var rows = DailyChecklistJson.Parse(currentJson).ToList();
        foreach (var key in lineKeys)
        {
            var lineId = Guid.Parse(key.AsSpan(ChecklistFieldPrefix.Length));
            var i = rows.FindIndex(x => x.Id == lineId);
            if (i < 0)
            {
                return currentJson;
            }

            rows[i] = diff[key] is ChecklistLineState state
                ? rows[i] with { IsDone = state.IsDone, DoneOn = state.DoneOn }
                : rows[i] with { IsDone = DiffCast(diff[key], rows[i].IsDone) };
        }

        return DailyChecklistJson.Serialize(rows);
    }

    private async Task UndoHabitEditAsync(Guid itemId, Dictionary<string, object?> diff)
    {
        var current = await FindItemAsync(itemId, CancellationToken.None);
        if (current is not HabitItem habit)
        {
            return;
        }

        await _inner.UpdateHabitAsync(itemId, UpdateHabitArgs.From(habit) with
        {
            Title = diff.TryGetValue(FieldTitle, out var title) ? DiffCast(title, habit.Title) : habit.Title,
            Notes = diff.TryGetValue(FieldNotes, out var notes) ? (string?)notes : habit.Notes,
            Tags = diff.TryGetValue(FieldTags, out var tags) ? (string?)tags : habit.Tags,
            Priority = diff.TryGetValue(FieldPriority, out var priority) ? DiffCast(priority, habit.Priority) : habit.Priority,
            TrackPlus = diff.TryGetValue(FieldTrackPlus, out var trackPlus) ? DiffCast(trackPlus, habit.TrackPlus) : habit.TrackPlus,
            TrackMinus = diff.TryGetValue(FieldTrackMinus, out var trackMinus) ? DiffCast(trackMinus, habit.TrackMinus) : habit.TrackMinus,
            ResetPeriod = diff.TryGetValue(FieldResetPeriod, out var resetPeriod) ? DiffCast(resetPeriod, habit.ResetPeriod) : habit.ResetPeriod,
            Counter = diff.TryGetValue(FieldCounter, out var counter) ? DiffCast(counter, habit.Counter) : habit.Counter,
            NegativeCounter = diff.TryGetValue(FieldNegativeCounter, out var negativeCounter) ? DiffCast(negativeCounter, habit.NegativeCounter) : habit.NegativeCounter,
            TargetCount = diff.TryGetValue(FieldTargetCount, out var targetCount) ? (int?)targetCount : habit.TargetCount,
            Weekdays = diff.TryGetValue(FieldWeekdays, out var weekdays) ? DiffCast(weekdays, habit.HabitWeekdays) : habit.HabitWeekdays,
            ChecklistJson = ApplyChecklistDiff(habit.ChecklistJson, diff)
        }, CancellationToken.None);
    }

    private async Task UndoTodoEditAsync(Guid itemId, Dictionary<string, object?> diff)
    {
        var current = await FindItemAsync(itemId, CancellationToken.None);
        if (current is not TodoItem todo)
        {
            return;
        }

        var restoredDue = diff.TryGetValue(FieldDueDate, out var dueDate) ? (DateOnly?)dueDate : todo.TodoDueDate;
        var args = (UpdateTodoArgs.From(todo) with
        {
            Title = diff.TryGetValue(FieldTitle, out var title) ? DiffCast(title, todo.Title) : todo.Title,
            Notes = diff.TryGetValue(FieldNotes, out var notes) ? (string?)notes : todo.Notes,
            Tags = diff.TryGetValue(FieldTags, out var tags) ? (string?)tags : todo.Tags,
            Priority = diff.TryGetValue(FieldPriority, out var priority) ? DiffCast(priority, todo.Priority) : todo.Priority,
            Repeat = diff.TryGetValue(FieldRepeat, out var repeat) ? DiffCast(repeat, todo.TodoRepeat) : todo.TodoRepeat,
            RepeatInterval = diff.TryGetValue(FieldInterval, out var interval) ? DiffCast(interval, todo.TodoRepeatInterval) : todo.TodoRepeatInterval,
            RepeatEndDate = diff.TryGetValue(FieldRepeatEndDate, out var endDate) ? (DateOnly?)endDate : todo.TodoRepeatEndDate,
            ChecklistJson = ApplyChecklistDiff(todo.ChecklistJson, diff)
        }).WithDueDate(restoredDue) with
        {
            RepeatAnchorDay = diff.TryGetValue(FieldRepeatAnchorDay, out var anchorDay) ? (int?)anchorDay : todo.TodoRepeatAnchorDay
        };
        await _inner.UpdateTodoAsync(itemId, args, CancellationToken.None);
    }

    private async Task UndoDailyEditAsync(Guid itemId, Dictionary<string, object?> diff)
    {
        var current = await FindItemAsync(itemId, CancellationToken.None);
        if (current is not DailyItem daily)
        {
            return;
        }

        await _inner.UpdateDailyAsync(itemId, UpdateDailyArgs.From(daily) with
        {
            Title = diff.TryGetValue(FieldTitle, out var title) ? DiffCast(title, daily.Title) : daily.Title,
            Notes = diff.TryGetValue(FieldNotes, out var notes) ? (string?)notes : daily.Notes,
            Tags = diff.TryGetValue(FieldTags, out var tags) ? (string?)tags : daily.Tags,
            Priority = diff.TryGetValue(FieldPriority, out var priority) ? DiffCast(priority, daily.Priority) : daily.Priority,
            StartDate = diff.TryGetValue(FieldStartDate, out var startDate) ? (DateOnly?)startDate : daily.DailyStartDate,
            Repeat = diff.TryGetValue(FieldRepeat, out var repeat) ? DiffCast(repeat, daily.DailyRepeat) : daily.DailyRepeat,
            RepeatInterval = diff.TryGetValue(FieldInterval, out var interval) ? DiffCast(interval, daily.DailyRepeatInterval) : daily.DailyRepeatInterval,
            Weekdays = diff.TryGetValue(FieldWeekdays, out var weekdays) ? DiffCast(weekdays, daily.DailyWeekdays) : daily.DailyWeekdays,
            ChecklistJson = ApplyChecklistDiff(daily.ChecklistJson, diff),
            Counter = diff.TryGetValue(FieldCounter, out var counter) ? DiffCast(counter, daily.Counter) : daily.Counter
        }, CancellationToken.None);
    }

    private void RegisterReplayUndo(
        string description,
        Func<Task> undoFunc,
        Func<Task> redoFunc,
        IReadOnlyCollection<string> conflictKeys,
        UndoReplayTarget target)
    {
        _undoService.RegisterUndo(
            description,
            undoFunc,
            redoFunc,
            conflictKeys,
            new UndoReplayGroup(
                description,
                [new UndoReplayRecord(target.ItemId, target.Section, target.Before, target.After)]));
    }

    private sealed record UndoReplayTarget(Guid ItemId, BoardSection Section, BoardItem? Before, BoardItem? After);

    /// <summary>
    ///     Applies one persisted record. The item must still be in the state the change left it in,
    ///     otherwise the history would overwrite a newer edit. A mismatch returns false and the
    ///     caller drops the stale entry.
    /// </summary>
    internal async Task<bool> ReplayAsync(
        UndoReplayRecord record,
        bool redo,
        CancellationToken cancellationToken)
    {
        var target = redo ? record.After : record.Before;
        var expected = redo ? record.Before : record.After;
        var current = await FindAnyItemAsync(record.ItemId, cancellationToken);
        if (!StatesMatch(current, expected))
        {
            return false;
        }

        await RestoreSnapshotAsync(record, target, cancellationToken);
        return true;
    }

    private static bool StatesMatch(BoardItem? current, BoardItem? expected)
    {
        if (current is null || expected is null)
        {
            return current is null && expected is null;
        }

        // Server timestamps move on their own. They must not make an otherwise identical item look changed.
        return Normalize(current) == Normalize(expected);
    }

    private static BoardItem Normalize(BoardItem item) =>
        item with { ServerUpdatedAtUtc = null, CreatedAtUtc = null };

    private async Task RestoreSnapshotAsync(
        UndoReplayRecord record,
        BoardItem? target,
        CancellationToken cancellationToken)
    {
        if (target is null)
        {
            var current = await FindAnyItemAsync(record.ItemId, cancellationToken);
            if (current is not null)
            {
                await _inner.DeleteItemAsync(current.Section, current.Id, cancellationToken);
            }

            return;
        }

        var existing = await FindAnyItemAsync(target.Id, cancellationToken);
        if (existing is null)
        {
            await _inner.CreateItemAsync(target.Section, target.Title, target.Id, cancellationToken);
            existing = await FindAnyItemAsync(target.Id, cancellationToken);
            if (existing is null)
            {
                return;
            }
        }
        else if (existing.Section != target.Section)
        {
            existing = await _inner.MoveItemAsync(existing.Section, target.Section, target.Id, cancellationToken);
            if (existing is null)
            {
                return;
            }
        }

        if (existing.IsArchived && !target.IsArchived)
        {
            existing = await _inner.UnarchiveItemAsync(target.Section, target.Id, cancellationToken);
            if (existing is null)
            {
                return;
            }
        }

        await RestoreSnapshotFieldsAsync(target, cancellationToken);

        if (target.IsArchived && !existing.IsArchived)
        {
            await _inner.ArchiveItemAsync(target.Section, target.Id, cancellationToken);
        }
    }

    private async Task RestoreSnapshotFieldsAsync(BoardItem target, CancellationToken cancellationToken)
    {
        switch (target)
        {
            case HabitItem habit:
                await _inner.UpdateHabitAsync(target.Id, UpdateHabitArgs.From(habit), cancellationToken);
                break;
            case DailyItem daily:
                await _inner.UpdateDailyAsync(target.Id, UpdateDailyArgs.From(daily), cancellationToken);
                await SyncCompletionAsync(BoardSection.Daily, target.Id, daily.IsCompleted, cancellationToken);
                break;
            case TodoItem todo:
                await _inner.UpdateTodoAsync(target.Id, UpdateTodoArgs.From(todo), cancellationToken);
                await SyncCompletionAsync(BoardSection.Todo, target.Id, todo.IsCompleted, cancellationToken);
                break;
        }
    }

    private async Task SyncCompletionAsync(
        BoardSection section,
        Guid itemId,
        bool targetCompleted,
        CancellationToken cancellationToken)
    {
        var current = await _inner.GetItemAsync(itemId, cancellationToken);
        var completed = current switch
        {
            DailyItem daily => daily.IsCompleted,
            TodoItem todo => todo.IsCompleted,
            _ => false
        };

        if (current is not null && completed != targetCompleted)
        {
            await _inner.ToggleItemAsync(section, itemId, cancellationToken);
        }
    }

    private async Task<BoardItem?> FindAnyItemAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var active = await _inner.GetItemAsync(itemId, cancellationToken);
        if (active is not null)
        {
            return active;
        }

        var archived = await _inner.GetArchivedSnapshotAsync(cancellationToken);
        IEnumerable<BoardItem> items = archived.Habits.Cast<BoardItem>()
            .Concat(archived.Dailies)
            .Concat(archived.Todos);
        return items.FirstOrDefault(x => x.Id == itemId);
    }

    private Task<BoardItem?> FindItemAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_inner.TryGetCachedSnapshot(out var cached) && cached is not null)
        {
            var hit = cached.Habits.Cast<BoardItem>().FirstOrDefault(x => x.Id == id)
                ?? cached.Dailies.Cast<BoardItem>().FirstOrDefault(x => x.Id == id)
                ?? cached.Todos.Cast<BoardItem>().FirstOrDefault(x => x.Id == id);
            if (hit is not null)
            {
                return Task.FromResult<BoardItem?>(hit);
            }
        }

        return _inner.GetItemAsync(id, cancellationToken);
    }
}
