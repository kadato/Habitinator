using System.Globalization;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.Web.Services;

/// <summary>Single-item edit tools: rename, due date, archive, tags, notes, and daily schedules.</summary>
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
                    var dueStr = root.TryGetProperty("dueDate", out var dProp) ? dProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    DateOnly? due = null;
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

                    var snapshot = await boards.GetSnapshotAsync(userId, 500, cancellationToken);
                    var todo = snapshot.Todos.FirstOrDefault(t => t.Id == itemId);
                    if (todo is null)
                    {
                        exec.Result = $"Error: to-do {itemId} not found. set_due_date only applies to todos.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(todo) with { DueDate = due }, cancellationToken);
                    exec.Result = due.HasValue ? $"Due date set to {due.Value:yyyy-MM-dd}." : "Due date cleared.";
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
}
