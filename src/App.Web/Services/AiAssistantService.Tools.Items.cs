using System.Globalization;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.Web.Services;

/// <summary>Single-item edit tools: rename, due date, priority, archive, tags, notes, and daily schedules.</summary>
public sealed partial class AiAssistantService
{
    private async Task ExecuteItemToolAsync(
        string toolName,
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        switch (toolName)
        {
            case "rename_item":
                await RunRenameItemAsync(root, userId, exec, cancellationToken);
                break;

            case "set_due_date":
                await RunSetDueDateAsync(root, userId, exec, cancellationToken);
                break;

            case "set_priority":
                await RunSetPriorityAsync(root, userId, exec, cancellationToken);
                break;

            case "archive_item":
                await RunArchiveItemAsync(root, userId, exec, cancellationToken);
                break;

            case "unarchive_item":
                await RunUnarchiveItemAsync(root, userId, exec, cancellationToken);
                break;

            case "update_tags":
                await RunUpdateTagsAsync(root, userId, exec, cancellationToken);
                break;

            case "append_notes":
                await RunAppendNotesAsync(root, userId, exec, cancellationToken);
                break;

            case "set_daily_weekdays":
                await RunSetDailyWeekdaysAsync(root, userId, exec, cancellationToken);
                break;

            case "set_habit_weekdays":
                await RunSetHabitWeekdaysAsync(root, userId, exec, cancellationToken);
                break;
        }
    }

    private async Task RunRenameItemAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var title = root.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : string.Empty;
        if (!TryReadItemId(root, out var itemId) || string.IsNullOrWhiteSpace(title))
        {
            exec.Result = "Error: valid itemId GUID and non-empty title are required.";
            exec.IsSuccess = false;
            return;
        }

        var (item, section) = await FindItemAsync(userId, itemId, cancellationToken);
        if (item is null || section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var clean = title.Trim();
        var result = await UpdateBoardItemAsync(userId, itemId, section, item, new BoardItemUpdate(
            habit => UpdateHabitArgs.From(habit) with { Title = clean },
            daily => UpdateDailyArgs.From(daily) with { Title = clean },
            todo => UpdateTodoArgs.From(todo) with { Title = clean }), cancellationToken);
        exec.Result = $"Renamed to '{clean}'.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunSetDueDateAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadDueDate(root, out var due, out var dueProvided, out var dueError))
        {
            exec.Result = dueError;
            exec.IsSuccess = false;
            return;
        }

        var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
        var todo = snapshot.Todos.FirstOrDefault(t => t.Id == itemId);
        if (todo is null)
        {
            exec.Result = $"Error: to-do {itemId} not found. set_due_date only applies to todos.";
            exec.IsSuccess = false;
            return;
        }

        if (!dueProvided)
        {
            due = todo.TodoDueDate;
        }

        if (!TryReadTodoRepeatInput(root, todo, out var repeatInput, out var repeatError))
        {
            exec.Result = repeatError;
            exec.IsSuccess = false;
            return;
        }

        var scheduleError = ValidateSchedule(due, repeatInput);
        if (scheduleError is not null)
        {
            exec.Result = scheduleError;
            exec.IsSuccess = false;
            return;
        }

        var (repeat, end, anchorDay) = ResolveSchedule(due, repeatInput, dueProvided, todo.TodoRepeatAnchorDay);
        var result = await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with
        {
            DueDate = due,
            Repeat = repeat,
            RepeatInterval = TodoRepeatSchedule.NormalizeInterval(repeatInput.Interval),
            RepeatEndDate = end,
            RepeatAnchorDay = anchorDay
        }, cancellationToken);
        exec.Result = DescribeTodoSchedule(due, repeat, repeatInput.Interval, end);
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunSetPriorityAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        if (!root.TryGetProperty("priority", out var priorityProp)
            || priorityProp.ValueKind != JsonValueKind.String
            || !BoardPriorityRules.TryParse(priorityProp.GetString(), out var priority))
        {
            exec.Result = "Error: priority must be None, Low, Medium, High, or Urgent.";
            exec.IsSuccess = false;
            return;
        }

        var (item, section) = await FindItemAsync(userId, itemId, cancellationToken);
        if (item is null || section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await UpdateBoardItemAsync(userId, itemId, section, item, new BoardItemUpdate(
            habit => UpdateHabitArgs.From(habit) with { Priority = priority },
            daily => UpdateDailyArgs.From(daily) with { Priority = priority },
            todo => UpdateTodoArgs.From(todo) with { Priority = priority }), cancellationToken);
        exec.Result = priority == BoardPriority.None
            ? "Priority cleared."
            : $"Priority set to {BoardPriorityRules.Label(priority)}.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunArchiveItemAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
        if (section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.ArchiveItemAsync(userId, section.Value, itemId, null, cancellationToken);
        exec.Result = $"Archived item {itemId}.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunUnarchiveItemAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
        if (section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.UnarchiveItemAsync(userId, section.Value, itemId, null, cancellationToken);
        exec.Result = result.Status == BoardMutationStatus.Ok
            ? $"Restored item {itemId}."
            : $"Error: item {itemId} returned {result.Status}.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunUpdateTagsAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var tags = root.TryGetProperty("tags", out var tagsProp) ? tagsProp.GetString() : null;
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        var (item, section) = await FindItemAsync(userId, itemId, cancellationToken);
        if (item is null || section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await UpdateBoardItemAsync(userId, itemId, section, item, new BoardItemUpdate(
            habit => UpdateHabitArgs.From(habit) with { Tags = tags },
            daily => UpdateDailyArgs.From(daily) with { Tags = tags },
            todo => UpdateTodoArgs.From(todo) with { Tags = tags }), cancellationToken);
        exec.Result = $"Tags updated to '{tags ?? "(cleared)"}'.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunAppendNotesAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var notesToAppend = root.TryGetProperty("notes", out var notesProp) ? notesProp.GetString() : string.Empty;
        if (!TryReadItemId(root, out var itemId) || string.IsNullOrWhiteSpace(notesToAppend))
        {
            exec.Result = "Error: valid itemId and non-empty notes are required.";
            exec.IsSuccess = false;
            return;
        }

        var (item, section) = await FindItemAsync(userId, itemId, cancellationToken);
        if (item is null || section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var mergedNotes = string.IsNullOrWhiteSpace(item.Notes) ? notesToAppend.Trim() : $"{item.Notes}\n{notesToAppend.Trim()}";
        var result = await UpdateBoardItemAsync(userId, itemId, section, item, new BoardItemUpdate(
            habit => UpdateHabitArgs.From(habit) with { Notes = mergedNotes },
            daily => UpdateDailyArgs.From(daily) with { Notes = mergedNotes },
            todo => UpdateTodoArgs.From(todo) with { Notes = mergedNotes }), cancellationToken);
        exec.Result = "Notes updated successfully.";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunSetDailyWeekdaysAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadWeekdayMask(root, out var mask))
        {
            exec.Result = "Error: weekdays must be 'weekdays', 'weekends', 'all', an integer bitmask 0-127, or day names.";
            exec.IsSuccess = false;
            return;
        }

        var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
        var daily = snapshot.Dailies.FirstOrDefault(d => d.Id == itemId);
        if (daily is null)
        {
            exec.Result = $"Error: daily {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.UpdateDailyAsync(
            userId,
            itemId,
            UpdateDailyArgs.From(daily) with { Weekdays = mask, Repeat = DailyRepeatType.Weekly },
            cancellationToken);
        exec.Result = $"Daily schedule updated (mask {mask}).";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    private async Task RunSetHabitWeekdaysAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = InvalidItemIdMessage;
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadWeekdayMask(root, out var rawMask))
        {
            exec.Result = "Error: weekdays must be 'weekdays', 'weekends', 'all', an integer bitmask 0-127, or day names.";
            exec.IsSuccess = false;
            return;
        }

        var mask = HabitSchedule.Normalize(rawMask);

        var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
        var habit = snapshot.Habits.FirstOrDefault(h => h.Id == itemId);
        if (habit is null)
        {
            exec.Result = $"Error: habit {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.UpdateHabitAsync(
            userId,
            itemId,
            UpdateHabitArgs.From(habit) with { Weekdays = mask },
            cancellationToken);
        exec.Result = mask == HabitSchedule.EveryDay
            ? "Habit schedule set to every day."
            : $"Habit schedule updated ({HabitSchedule.Label(mask)}).";
        exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
    }

    /// <summary>Reads an item id from the shared <c>itemId</c> property.</summary>
    private static bool TryReadItemId(JsonElement root, out Guid itemId)
    {
        var idText = root.TryGetProperty(AiJsonKeys.ItemId, out var idProp) ? idProp.GetString() : string.Empty;
        return Guid.TryParse(idText, out itemId);
    }

    /// <summary>Resolves the section and the item in one read so both callers share the same not-found path.</summary>
    private async Task<(BoardItem? Item, BoardSection? Section)> FindItemAsync(
        Guid userId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
        if (section is null)
        {
            return (null, null);
        }

        var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
        var item = snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
        return (item, section);
    }

    /// <summary>One edit expressed per section, so a single id works for habits, dailies, and todos.</summary>
    private sealed record BoardItemUpdate(
        Func<HabitItem, UpdateHabitArgs> Habit,
        Func<DailyItem, UpdateDailyArgs> Daily,
        Func<TodoItem, UpdateTodoArgs> Todo);

    private async Task<BoardMutationResult> UpdateBoardItemAsync(
        Guid userId,
        Guid itemId,
        BoardSection? section,
        BoardItem item,
        BoardItemUpdate update,
        CancellationToken cancellationToken) =>
        item switch
        {
            HabitItem habit when section == BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, update.Habit(habit), cancellationToken),
            DailyItem daily when section == BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, update.Daily(daily), cancellationToken),
            TodoItem todo when section == BoardSection.Todo => await boards.UpdateTodoAsync(userId, itemId, update.Todo(todo), cancellationToken),
            _ => new BoardMutationResult(BoardMutationStatus.NotFound, null)
        };

    private static bool TryReadDueDate(JsonElement root, out DateOnly? due, out bool provided, out string error)
    {
        due = null;
        provided = root.TryGetProperty("dueDate", out var dueProp);
        error = string.Empty;
        if (!provided || dueProp.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        var dueText = dueProp.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(dueText))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(dueText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDue))
        {
            error = "Error: dueDate must be yyyy-MM-dd or empty to clear.";
            return false;
        }

        due = parsedDue;
        return true;
    }

    /// <summary>Repeat rule, interval, and end date as sent by the model, before normalization.</summary>
    private sealed record TodoRepeatInput(TodoRepeatType Repeat, int Interval, DateOnly? End, bool RepeatRequested);

    private static bool TryReadTodoRepeatInput(JsonElement root, TodoItem todo, out TodoRepeatInput input, out string error)
    {
        input = new TodoRepeatInput(todo.TodoRepeat, todo.TodoRepeatInterval, todo.TodoRepeatEndDate, false);
        error = string.Empty;
        if (!TryReadRepeat(root, todo, out var repeat, out var requested, out error))
        {
            return false;
        }

        if (!TryReadRepeatInterval(root, todo, out var interval, out error))
        {
            return false;
        }

        if (!TryReadRepeatEnd(root, todo, out var end, out error))
        {
            return false;
        }

        input = new TodoRepeatInput(repeat, interval, end, requested);
        return true;
    }

    private static bool TryReadRepeat(
        JsonElement root,
        TodoItem todo,
        out TodoRepeatType repeat,
        out bool requested,
        out string error)
    {
        repeat = todo.TodoRepeat;
        requested = false;
        error = string.Empty;
        if (!root.TryGetProperty("repeat", out var repeatProp) || repeatProp.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        requested = true;
        if (repeatProp.ValueKind != JsonValueKind.String
            || !TryParseTodoRepeat(repeatProp.GetString(), out var parsedRepeat))
        {
            error = "Error: repeat must be None, Daily, Weekly, Monthly, or Yearly.";
            return false;
        }

        repeat = parsedRepeat;
        return true;
    }

    private static bool TryReadRepeatInterval(JsonElement root, TodoItem todo, out int interval, out string error)
    {
        interval = todo.TodoRepeatInterval;
        error = string.Empty;
        if (!root.TryGetProperty("repeatInterval", out var intervalProp) || intervalProp.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (intervalProp.ValueKind != JsonValueKind.Number
            || !intervalProp.TryGetInt32(out var parsedInterval)
            || parsedInterval is < 1 or > TodoRepeatSchedule.MaxInterval)
        {
            error = $"Error: repeatInterval must be 1 to {TodoRepeatSchedule.MaxInterval}.";
            return false;
        }

        interval = parsedInterval;
        return true;
    }

    private static bool TryReadRepeatEnd(JsonElement root, TodoItem todo, out DateOnly? end, out string error)
    {
        end = todo.TodoRepeatEndDate;
        error = string.Empty;
        if (!root.TryGetProperty("repeatEndDate", out var endProp) || endProp.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        var endText = endProp.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(endText))
        {
            end = null;
            return true;
        }

        if (!DateOnly.TryParseExact(endText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEnd))
        {
            error = "Error: repeatEndDate must be yyyy-MM-dd or empty for no end.";
            return false;
        }

        end = parsedEnd;
        return true;
    }

    private static string? ValidateSchedule(DateOnly? due, TodoRepeatInput input)
    {
        if (input.RepeatRequested && input.Repeat != TodoRepeatType.None && due is null)
        {
            return "Error: a repeat needs a due date. Set dueDate first.";
        }

        if (input.End is { } lastEnd && due is { } firstDue && lastEnd < firstDue)
        {
            return "Error: repeatEndDate must be on or after dueDate.";
        }

        return null;
    }

    /// <summary>
    ///     Clears repeat fields that no longer make sense. No due date means no repeat,
    ///     and a one-off keeps no end date.
    /// </summary>
    private static (TodoRepeatType Repeat, DateOnly? End, int? AnchorDay) ResolveSchedule(
        DateOnly? due,
        TodoRepeatInput input,
        bool dueProvided,
        int? existingAnchorDay)
    {
        var repeat = input.Repeat;
        var end = input.End;
        if (due is null)
        {
            repeat = TodoRepeatType.None;
            end = null;
        }
        else if (repeat == TodoRepeatType.None)
        {
            end = null;
        }

        var anchorDay = dueProvided || input.RepeatRequested
            ? TodoRepeatSchedule.AnchorDayFor(repeat, due)
            : existingAnchorDay;
        return (repeat, end, anchorDay);
    }

    /// <summary>
    ///     Reads the weekday spec from the numeric/string/array <c>weekdays</c> or <c>days</c>
    ///     property with the shared parser. Invalid values fail instead of silently using every day.
    /// </summary>
    private static bool TryReadWeekdayMask(JsonElement root, out int mask)
    {
        mask = DailyWeekdays.None;
        if (!root.TryGetProperty("days", out var prop) && !root.TryGetProperty("weekdays", out prop))
        {
            return false;
        }

        switch (prop.ValueKind)
        {
            case JsonValueKind.Number:
                return prop.TryGetInt32(out var numeric)
                       && ToolInputRules.TryParseWeekdaySpec(
                           numeric.ToString(CultureInfo.InvariantCulture),
                           out mask);
            case JsonValueKind.String:
                return ToolInputRules.TryParseWeekdaySpec(prop.GetString(), out mask);
            case JsonValueKind.Array:
                List<string> names = [];
                foreach (var element in prop.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String || element.GetString() is not { } name)
                    {
                        return false;
                    }

                    names.Add(name);
                }

                return ToolInputRules.TryParseWeekdayNames(names, out mask, out _);
            default:
                return false;
        }
    }

    private static bool TryParseTodoRepeat(string? value, out TodoRepeatType repeat)
    {
        repeat = TodoRepeatType.None;
        var text = value?.Trim();
        return !string.IsNullOrEmpty(text)
               && !char.IsDigit(text[0])
               && Enum.TryParse(text, ignoreCase: true, out repeat)
               && Enum.IsDefined(repeat);
    }

    private static string DescribeTodoSchedule(
        DateOnly? due,
        TodoRepeatType repeat,
        int interval,
        DateOnly? end)
    {
        if (due is null)
        {
            return "Due date cleared. The repeat rule was cleared too.";
        }

        if (repeat == TodoRepeatType.None)
        {
            return $"Due date set to {due.Value:yyyy-MM-dd}. No repeat.";
        }

        var label = TodoRepeatSchedule.Label(repeat, interval).ToLowerInvariant();
        var ends = end is { } last ? $" until {last:yyyy-MM-dd}" : string.Empty;
        return $"Due date set to {due.Value:yyyy-MM-dd}. Repeats {label}{ends}.";
    }
}
