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
                    var item = current.Habits.Concat(current.Dailies).Concat(current.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var clean = title.Trim();
                    BoardMutationResult result = section switch
                    {
                        BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(item) with { Title = clean }, cancellationToken),
                        BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(item) with { Title = clean }, cancellationToken),
                        _ => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(item) with { Title = clean }, cancellationToken)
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
                    var item = snapshot.Habits.Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    BoardMutationResult result = section.Value switch
                    {
                        BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(item) with { Tags = tagsStr }, cancellationToken),
                        BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(item) with { Tags = tagsStr }, cancellationToken),
                        _ => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(item) with { Tags = tagsStr }, cancellationToken)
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
                    var item = snapshot.Habits.Concat(snapshot.Dailies).Concat(snapshot.Todos).FirstOrDefault(i => i.Id == itemId);
                    if (item is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var mergedNotes = string.IsNullOrWhiteSpace(item.Notes) ? notesToAppend.Trim() : $"{item.Notes}\n{notesToAppend.Trim()}";
                    BoardMutationResult result = section.Value switch
                    {
                        BoardSection.Habit => await boards.UpdateHabitAsync(userId, itemId, UpdateHabitArgs.From(item) with { Notes = mergedNotes }, cancellationToken),
                        BoardSection.Daily => await boards.UpdateDailyAsync(userId, itemId, UpdateDailyArgs.From(item) with { Notes = mergedNotes }, cancellationToken),
                        _ => await boards.UpdateTodoAsync(userId, itemId, UpdateTodoArgs.From(item) with { Notes = mergedNotes }, cancellationToken)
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

                    var mask = DailyWeekdays.All;
                    var propFound = root.TryGetProperty("days", out var wProp) || root.TryGetProperty("weekdays", out wProp);
                    if (propFound)
                    {
                        if (wProp.ValueKind == JsonValueKind.Number)
                        {
                            mask = DailyWeekdays.Normalize(wProp.GetInt32());
                        }
                        else if (wProp.ValueKind == JsonValueKind.String)
                        {
                            var s = wProp.GetString()?.ToLowerInvariant();
                            mask = s switch
                            {
                                "weekdays" => DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday),
                                "weekends" => DailyWeekdays.From(DayOfWeek.Saturday, DayOfWeek.Sunday),
                                "all" or "everyday" => DailyWeekdays.All,
                                _ => DailyWeekdays.All
                            };
                        }
                        else if (wProp.ValueKind == JsonValueKind.Array)
                        {
                            var days = new List<DayOfWeek>();
                            foreach (var elem in wProp.EnumerateArray())
                            {
                                if (elem.GetString() is { } str && Enum.TryParse<DayOfWeek>(str, true, out var dow))
                                {
                                    days.Add(dow);
                                }
                            }
                            mask = days.Count > 0 ? DailyWeekdays.From([.. days]) : DailyWeekdays.All;
                        }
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
        }
    }
}
