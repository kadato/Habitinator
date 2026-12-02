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
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    var title = root.TryGetProperty("title", out var tProp) ? tProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId) || string.IsNullOrWhiteSpace(title))
                    {
                        exec.Result = "Error: valid itemId GUID and non-empty title are required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var current = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var item = current.Habits.Cast<BoardItem>().Concat(current.Dailies).Concat(current.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var clean = title.Trim();
                    BoardMutationResult result = item switch
                    {
                        HabitItem habit when section == BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(habit) with { Title = clean }, cancellationToken),
                        DailyItem daily when section == BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(daily) with { Title = clean }, cancellationToken),
                        TodoItem todo when section == BoardSection.Todo => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with { Title = clean }, cancellationToken),
                        _ => new BoardMutationResult(BoardMutationStatus.NotFound, null)
                    };
                    exec.Result = $"Renamed to '{clean}'.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "set_due_date":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    DateOnly? due = null;
                    var dueProvided = root.TryGetProperty("dueDate", out var dProp);
                    if (dueProvided && dProp.ValueKind != JsonValueKind.Null)
                    {
                        var dueStr = dProp.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(dueStr))
                        {
                            if (!DateOnly.TryParseExact(dueStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDue))
                            {
                                exec.Result = "Error: dueDate must be yyyy-MM-dd or empty to clear.";
                                exec.IsSuccess = false;
                                break;
                            }

                            due = parsedDue;
                        }
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var todo = snapshot.Todos.FirstOrDefault(t => t.Id == itemId);
                    if (todo is null)
                    {
                        exec.Result = $"Error: to-do {itemId} not found. set_due_date only applies to todos.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!dueProvided)
                    {
                        due = todo.TodoDueDate;
                    }

                    var repeat = todo.TodoRepeat;
                    var repeatRequested = false;
                    if (root.TryGetProperty("repeat", out var repeatProp) && repeatProp.ValueKind != JsonValueKind.Null)
                    {
                        repeatRequested = true;
                        if (repeatProp.ValueKind != JsonValueKind.String
                            || !TryParseTodoRepeat(repeatProp.GetString(), out var parsedRepeat))
                        {
                            exec.Result = "Error: repeat must be None, Daily, Weekly, Monthly, or Yearly.";
                            exec.IsSuccess = false;
                            break;
                        }

                        repeat = parsedRepeat;
                    }

                    var interval = todo.TodoRepeatInterval;
                    if (root.TryGetProperty("repeatInterval", out var intervalProp) && intervalProp.ValueKind != JsonValueKind.Null)
                    {
                        if (intervalProp.ValueKind != JsonValueKind.Number
                            || !intervalProp.TryGetInt32(out var parsedInterval)
                            || parsedInterval is < 1 or > TodoRepeatSchedule.MaxInterval)
                        {
                            exec.Result = $"Error: repeatInterval must be 1 to {TodoRepeatSchedule.MaxInterval}.";
                            exec.IsSuccess = false;
                            break;
                        }

                        interval = parsedInterval;
                    }

                    var end = todo.TodoRepeatEndDate;
                    if (root.TryGetProperty("repeatEndDate", out var endProp) && endProp.ValueKind != JsonValueKind.Null)
                    {
                        var endStr = endProp.GetString() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(endStr))
                        {
                            end = null;
                        }
                        else if (DateOnly.TryParseExact(endStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedEnd))
                        {
                            end = parsedEnd;
                        }
                        else
                        {
                            exec.Result = "Error: repeatEndDate must be yyyy-MM-dd or empty for no end.";
                            exec.IsSuccess = false;
                            break;
                        }
                    }

                    if (repeatRequested && repeat != TodoRepeatType.None && due is null)
                    {
                        exec.Result = "Error: a repeat needs a due date. Set dueDate first.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (end is { } lastEnd && due is { } firstDue && lastEnd < firstDue)
                    {
                        exec.Result = "Error: repeatEndDate must be on or after dueDate.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (due is null)
                    {
                        repeat = TodoRepeatType.None;
                        end = null;
                    }
                    else if (repeat == TodoRepeatType.None)
                    {
                        end = null;
                    }

                    var anchorDay = dueProvided || repeatRequested
                        ? TodoRepeatSchedule.AnchorDayFor(repeat, due)
                        : todo.TodoRepeatAnchorDay;
                    var result = await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with
                    {
                        DueDate = due,
                        Repeat = repeat,
                        RepeatInterval = TodoRepeatSchedule.NormalizeInterval(interval),
                        RepeatEndDate = end,
                        RepeatAnchorDay = anchorDay
                    }, cancellationToken);
                    exec.Result = DescribeTodoSchedule(due, repeat, interval, end);
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "set_priority":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!root.TryGetProperty("priority", out var priorityProp)
                        || priorityProp.ValueKind != JsonValueKind.String
                        || !BoardPriorityRules.TryParse(priorityProp.GetString(), out var priority))
                    {
                        exec.Result = "Error: priority must be None, Low, Medium, High, or Urgent.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var item = snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    BoardMutationResult result = item switch
                    {
                        HabitItem habit when section == BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(habit) with { Priority = priority }, cancellationToken),
                        DailyItem daily when section == BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(daily) with { Priority = priority }, cancellationToken),
                        TodoItem todo when section == BoardSection.Todo => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with { Priority = priority }, cancellationToken),
                        _ => new BoardMutationResult(BoardMutationStatus.NotFound, null)
                    };
                    exec.Result = priority == BoardPriority.None
                        ? "Priority cleared."
                        : $"Priority set to {BoardPriorityRules.Label(priority)}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "archive_item":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.ArchiveItemAsync(userId, section.Value, itemId, null, cancellationToken);
                    exec.Result = $"Archived item {itemId}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "unarchive_item":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.UnarchiveItemAsync(userId, section.Value, itemId, null, cancellationToken);
                    exec.Result = result.Status == BoardMutationStatus.Ok
                        ? $"Restored item {itemId}."
                        : $"Error: item {itemId} returned {result.Status}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "update_tags":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    var tagsStr = root.TryGetProperty("tags", out var tgProp) ? tgProp.GetString() : null;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var item = snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    BoardMutationResult result = item switch
                    {
                        HabitItem habit when section == BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(habit) with { Tags = tagsStr }, cancellationToken),
                        DailyItem daily when section == BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(daily) with { Tags = tagsStr }, cancellationToken),
                        TodoItem todo when section == BoardSection.Todo => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with { Tags = tagsStr }, cancellationToken),
                        _ => new BoardMutationResult(BoardMutationStatus.NotFound, null)
                    };
                    exec.Result = $"Tags updated to '{tagsStr ?? "(cleared)"}'.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "append_notes":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    var notesToAppend = root.TryGetProperty("notes", out var nProp) ? nProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId) || string.IsNullOrWhiteSpace(notesToAppend))
                    {
                        exec.Result = "Error: valid itemId and non-empty notes are required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var item = snapshot.Habits.Cast<BoardItem>().Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var mergedNotes = string.IsNullOrWhiteSpace(item.Notes) ? notesToAppend.Trim() : $"{item.Notes}\n{notesToAppend.Trim()}";
                    BoardMutationResult result = item switch
                    {
                        HabitItem habit when section == BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(habit) with { Notes = mergedNotes }, cancellationToken),
                        DailyItem daily when section == BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(daily) with { Notes = mergedNotes }, cancellationToken),
                        TodoItem todo when section == BoardSection.Todo => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with { Notes = mergedNotes }, cancellationToken),
                        _ => new BoardMutationResult(BoardMutationStatus.NotFound, null)
                    };
                    exec.Result = "Notes updated successfully.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "set_daily_weekdays":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!TryReadWeekdayMask(root, out var mask))
                    {
                        exec.Result = "Error: weekdays must be 'weekdays', 'weekends', 'all', an integer bitmask 0-127, or day names.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var daily = snapshot.Dailies.FirstOrDefault(d => d.Id == itemId);
                    if (daily is null)
                    {
                        exec.Result = $"Error: daily {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.UpdateDailyAsync(
                        userId,
                        itemId,
                        UpdateDailyArgs.From(daily) with { Weekdays = mask, Repeat = DailyRepeatType.Weekly },
                        cancellationToken);
                    exec.Result = $"Daily schedule updated (mask {mask}).";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "set_habit_weekdays":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!TryReadWeekdayMask(root, out var rawMask))
                    {
                        exec.Result = "Error: weekdays must be 'weekdays', 'weekends', 'all', an integer bitmask 0-127, or day names.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var mask = HabitSchedule.Normalize(rawMask);

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var habit = snapshot.Habits.FirstOrDefault(h => h.Id == itemId);
                    if (habit is null)
                    {
                        exec.Result = $"Error: habit {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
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
                    break;
                }
        }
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
