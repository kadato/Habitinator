using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public sealed class UndoableBoardDataService(IBoardDataService inner, IUndoService undoService) : IBoardDataService
{
    private readonly IBoardDataService _inner = inner;
    private readonly IUndoService _undoService = undoService;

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
            _undoService.RegisterUndo($"Archive \"{item.Title}\"", async () =>
            {
                await _inner.UnarchiveItemAsync(section, itemId, CancellationToken.None);
            }, [ItemKey(itemId)]);
        }
        return result;
    }

    public async Task<BoardItem?> UnarchiveItemAsync(BoardSection section, Guid itemId, CancellationToken cancellationToken = default)
    {
        var result = await _inner.UnarchiveItemAsync(section, itemId, cancellationToken);
        if (result is not null && !_undoService.IsUndoing)
        {
            _undoService.RegisterUndo($"Unarchive \"{result.Title}\"", async () =>
            {
                await _inner.ArchiveItemAsync(section, itemId, CancellationToken.None);
            }, [ItemKey(itemId)]);
        }
        return result;
    }

    public async Task<BoardItem?> MoveItemAsync(BoardSection section, BoardSection targetSection, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await FindItemAsync(itemId, cancellationToken);
        var result = await _inner.MoveItemAsync(section, targetSection, itemId, cancellationToken);
        if (result is not null && item is not null && section != targetSection && !_undoService.IsUndoing)
        {
            _undoService.RegisterUndo($"Move \"{item.Title}\" to {SectionName(targetSection)}", async () =>
            {
                await MoveBackAsync(targetSection, section, itemId);
                await RestoreSectionFieldsAsync(item);
            }, [ItemKey(itemId)]);
        }
        return result;
    }

    private Task<BoardItem?> MoveBackAsync(BoardSection fromSection, BoardSection toSection, Guid itemId) =>
        _inner.MoveItemAsync(fromSection, toSection, itemId, CancellationToken.None);

    private static string SectionName(BoardSection section) => section switch
    {
        BoardSection.Habit => "Habits",
        BoardSection.Daily => "Dailies",
        _ => "To-dos"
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
            _undoService.RegisterUndo($"Add \"{item.Title}\"", async () =>
            {
                await _inner.DeleteItemAsync(section, item.Id, CancellationToken.None);
            }, [ItemKey(item.Id)]);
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
            _undoService.RegisterUndo($"Rename \"{oldTitle}\" to \"{result.Title}\"", async () =>
            {
                await _inner.RenameItemAsync(section, itemId, oldTitle, CancellationToken.None);
            }, [$"item:{itemId:N}:title"]);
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
            _undoService.RegisterUndo($"Delete \"{item.Title}\"", async () =>
            {
                await RestoreDeletedItemAsync(item);
            }, [ItemKey(item.Id)]);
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
            }, [$"item:{itemId:N}:completed"]);
        }
        return result;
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
            _undoService.RegisterUndo($"Incremented \"{item.Title}\"", async () =>
            {
                var current = await FindItemAsync(itemId, CancellationToken.None);
                if (current is HabitItem habit)
                {
                    await _inner.UpdateHabitAsync(
                        itemId,
                        UpdateHabitArgs.From(habit) with { Counter = Math.Max(0, habit.Counter - 1) },
                        CancellationToken.None);
                }
            }, [$"item:{itemId:N}:counter"]);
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
            _undoService.RegisterUndo($"Decremented \"{item.Title}\"", async () =>
            {
                var current = await FindItemAsync(itemId, CancellationToken.None);
                if (current is HabitItem habit)
                {
                    await _inner.UpdateHabitAsync(
                        itemId,
                        UpdateHabitArgs.From(habit) with { NegativeCounter = Math.Max(0, habit.NegativeCounter - 1) },
                        CancellationToken.None);
                }
            }, [$"item:{itemId:N}:counter"]);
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
            _undoService.RegisterUndo(
                $"Edit \"{item.Title}\"",
                () => UndoHabitEditAsync(itemId, diff),
                KeysFor(itemId, diff));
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
            _undoService.RegisterUndo(
                $"Edit \"{item.Title}\"",
                () => UndoTodoEditAsync(itemId, diff),
                KeysFor(itemId, diff));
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
            _undoService.RegisterUndo(
                $"Edit \"{item.Title}\"",
                () => UndoDailyEditAsync(itemId, diff),
                KeysFor(itemId, diff));
        }
        return result;
    }

    private const string FieldTitle = "title";
    private const string FieldNotes = "notes";
    private const string FieldTags = "tags";
    private const string FieldPriority = "priority";
    private const string FieldCounter = "counter";
    private const string FieldNegativeCounter = "negcounter";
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

    private static Dictionary<string, object?> DiffHabit(HabitItem item, UpdateHabitArgs args)
    {
        var diff = new Dictionary<string, object?>();
        if (!string.Equals(item.Title, args.Title, StringComparison.Ordinal))
        {
            diff[FieldTitle] = item.Title;
        }
        if (!string.Equals(item.Notes, args.Notes, StringComparison.Ordinal))
        {
            diff[FieldNotes] = item.Notes;
        }
        if (!string.Equals(item.Tags, args.Tags, StringComparison.Ordinal))
        {
            diff[FieldTags] = item.Tags;
        }
        if (item.Priority != args.Priority)
        {
            diff[FieldPriority] = item.Priority;
        }
        if (item.TrackPlus != args.TrackPlus)
        {
            diff["trackplus"] = item.TrackPlus;
        }
        if (item.TrackMinus != args.TrackMinus)
        {
            diff["trackminus"] = item.TrackMinus;
        }
        if (item.ResetPeriod != args.ResetPeriod)
        {
            diff["resetperiod"] = item.ResetPeriod;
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
            diff["targetcount"] = item.TargetCount;
        }
        if (HabitSchedule.Normalize(item.HabitWeekdays) != HabitSchedule.Normalize(args.Weekdays))
        {
            diff["weekdays"] = item.HabitWeekdays;
        }
        DiffChecklist(diff, item.ChecklistJson, args.ChecklistJson);
        return diff;
    }

    private static Dictionary<string, object?> DiffTodo(TodoItem item, UpdateTodoArgs args)
    {
        var diff = new Dictionary<string, object?>();
        if (!string.Equals(item.Title, args.Title, StringComparison.Ordinal))
        {
            diff[FieldTitle] = item.Title;
        }
        if (!string.Equals(item.Notes, args.Notes, StringComparison.Ordinal))
        {
            diff[FieldNotes] = item.Notes;
        }
        if (!string.Equals(item.Tags, args.Tags, StringComparison.Ordinal))
        {
            diff[FieldTags] = item.Tags;
        }
        if (item.Priority != args.Priority)
        {
            diff[FieldPriority] = item.Priority;
        }
        if (!DatesEqual(item.TodoDueDate, args.DueDate))
        {
            diff["duedate"] = item.TodoDueDate;
        }
        DiffChecklist(diff, item.ChecklistJson, args.ChecklistJson);
        return diff;
    }

    private static Dictionary<string, object?> DiffDaily(DailyItem item, UpdateDailyArgs args)
    {
        var diff = new Dictionary<string, object?>();
        if (!string.Equals(item.Title, args.Title, StringComparison.Ordinal))
        {
            diff[FieldTitle] = item.Title;
        }
        if (!string.Equals(item.Notes, args.Notes, StringComparison.Ordinal))
        {
            diff[FieldNotes] = item.Notes;
        }
        if (!string.Equals(item.Tags, args.Tags, StringComparison.Ordinal))
        {
            diff[FieldTags] = item.Tags;
        }
        if (item.Priority != args.Priority)
        {
            diff[FieldPriority] = item.Priority;
        }
        if (!DatesEqual(item.DailyStartDate, args.StartDate))
        {
            diff["startdate"] = item.DailyStartDate;
        }
        if (item.DailyRepeat != args.Repeat)
        {
            diff["repeat"] = item.DailyRepeat;
        }
        if (item.DailyRepeatInterval != args.RepeatInterval)
        {
            diff["interval"] = item.DailyRepeatInterval;
        }
        if (item.DailyWeekdays != args.Weekdays)
        {
            diff["weekdays"] = item.DailyWeekdays;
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
            diff["checklist"] = beforeJson;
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
        if (diff.TryGetValue("checklist", out var whole))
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
            TrackPlus = diff.TryGetValue("trackplus", out var trackPlus) ? DiffCast(trackPlus, habit.TrackPlus) : habit.TrackPlus,
            TrackMinus = diff.TryGetValue("trackminus", out var trackMinus) ? DiffCast(trackMinus, habit.TrackMinus) : habit.TrackMinus,
            ResetPeriod = diff.TryGetValue("resetperiod", out var resetPeriod) ? DiffCast(resetPeriod, habit.ResetPeriod) : habit.ResetPeriod,
            Counter = diff.TryGetValue(FieldCounter, out var counter) ? DiffCast(counter, habit.Counter) : habit.Counter,
            NegativeCounter = diff.TryGetValue(FieldNegativeCounter, out var negativeCounter) ? DiffCast(negativeCounter, habit.NegativeCounter) : habit.NegativeCounter,
            TargetCount = diff.TryGetValue("targetcount", out var targetCount) ? (int?)targetCount : habit.TargetCount,
            Weekdays = diff.TryGetValue("weekdays", out var weekdays) ? DiffCast(weekdays, habit.HabitWeekdays) : habit.HabitWeekdays,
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

        var restoredDue = diff.TryGetValue("duedate", out var dueDate) ? (DateOnly?)dueDate : todo.TodoDueDate;
        var args = (UpdateTodoArgs.From(todo) with
        {
            Title = diff.TryGetValue(FieldTitle, out var title) ? DiffCast(title, todo.Title) : todo.Title,
            Notes = diff.TryGetValue(FieldNotes, out var notes) ? (string?)notes : todo.Notes,
            Tags = diff.TryGetValue(FieldTags, out var tags) ? (string?)tags : todo.Tags,
            Priority = diff.TryGetValue(FieldPriority, out var priority) ? DiffCast(priority, todo.Priority) : todo.Priority,
            ChecklistJson = ApplyChecklistDiff(todo.ChecklistJson, diff)
        }).WithDueDate(restoredDue);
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
            StartDate = diff.TryGetValue("startdate", out var startDate) ? (DateOnly?)startDate : daily.DailyStartDate,
            Repeat = diff.TryGetValue("repeat", out var repeat) ? DiffCast(repeat, daily.DailyRepeat) : daily.DailyRepeat,
            RepeatInterval = diff.TryGetValue("interval", out var interval) ? DiffCast(interval, daily.DailyRepeatInterval) : daily.DailyRepeatInterval,
            Weekdays = diff.TryGetValue("weekdays", out var weekdays) ? DiffCast(weekdays, daily.DailyWeekdays) : daily.DailyWeekdays,
            ChecklistJson = ApplyChecklistDiff(daily.ChecklistJson, diff),
            Counter = diff.TryGetValue(FieldCounter, out var counter) ? DiffCast(counter, daily.Counter) : daily.Counter
        }, CancellationToken.None);
    }

    private static bool DatesEqual(DateOnly? itemDate, DateOnly? otherDate) =>
        itemDate == otherDate;

    private async Task<BoardItem?> FindItemAsync(Guid id, CancellationToken cancellationToken)
    {
        return await _inner.GetItemAsync(id, cancellationToken);
    }
}
