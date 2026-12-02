using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.Web.Services;

/// <summary>Board read and create tools: summary, snapshot, single and batch item creation, toggles, and habit counters.</summary>
public sealed partial class AiAssistantService
{
    private async Task ExecuteBoardToolAsync(
        string toolName,
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        switch (toolName)
        {
            case "get_board_summary":
                {
                    var snapshot = await boards.GetSnapshotAsync(userId, 200, cancellationToken);
                    var today = await boards.TodayAsync(userId, cancellationToken);
                    var format = root.TryGetProperty("format", out var f) ? f.GetString() : "markdown";

                    if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
                    {
                        var summaryObj = new
                        {
                            Date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            HabitsCount = snapshot.Habits.Count,
                            DailiesCount = snapshot.Dailies.Count,
                            DailiesDone = snapshot.Dailies.Count(d => d.IsCompleted),
                            DailiesPending = snapshot.Dailies.Count(d => !d.IsCompleted),
                            TodosActive = snapshot.Todos.Count(t => !t.IsCompleted),
                            TodosOverdue = snapshot.Todos.Count(t => !t.IsCompleted && t.TodoDueDate.HasValue && t.TodoDueDate.Value < today)
                        };
                        exec.Result = JsonSerializer.Serialize(summaryObj, Json);
                    }
                    else
                    {
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine(CultureInfo.InvariantCulture, $"# Board Summary ({today:yyyy-MM-dd})");
                        var overdue = snapshot.Todos.Where(t => !t.IsCompleted && t.TodoDueDate.HasValue && t.TodoDueDate.Value < today).ToList();
                        sb.AppendLine(CultureInfo.InvariantCulture, $"**Overdue todos:** {overdue.Count}");
                        foreach (var t in overdue.Take(10))
                        {
                            sb.AppendLine(CultureInfo.InvariantCulture, $"- [ ] {t.Title} (due {t.TodoDueDate!.Value:yyyy-MM-dd}) [ID: {t.Id}]");
                        }
                        sb.AppendLine(CultureInfo.InvariantCulture, $"**Dailies:** {snapshot.Dailies.Count(d => d.IsCompleted)}/{snapshot.Dailies.Count} done");
                        foreach (var d in snapshot.Dailies.Where(d => !d.IsCompleted).Take(20))
                        {
                            sb.AppendLine(CultureInfo.InvariantCulture, $"- [ ] {d.Title} (streak: {d.Counter}) [ID: {d.Id}]");
                        }
                        sb.AppendLine(CultureInfo.InvariantCulture, $"**Todos:** {snapshot.Todos.Count(t => !t.IsCompleted)} active");
                        foreach (var t in snapshot.Todos.Where(t => !t.IsCompleted).OrderBy(t => t.TodoDueDate ?? new DateOnly(9999, 12, 31)).Take(20))
                        {
                            var due = t.TodoDueDate.HasValue ? $" (due {t.TodoDueDate.Value:yyyy-MM-dd})" : "";
                            sb.AppendLine(CultureInfo.InvariantCulture, $"- [ ] {t.Title}{due} [ID: {t.Id}]");
                        }
                        sb.AppendLine(CultureInfo.InvariantCulture, $"**Habits:** {snapshot.Habits.Count} tracked");
                        foreach (var h in snapshot.Habits.Take(15))
                        {
                            sb.AppendLine(CultureInfo.InvariantCulture, $"- {h.Title}: +{h.Counter}/-{h.NegativeCounter} [ID: {h.Id}]");
                        }
                        exec.Result = sb.ToString();
                    }
                    exec.IsSuccess = true;
                    break;
                }

            case "get_snapshot":
                {
                    var snapshot = await boards.GetSnapshotAsync(userId, 200, cancellationToken);
                    var items = new
                    {
                        Habits = snapshot.Habits.Select(h => new { h.Id, h.Title, h.Counter, h.NegativeCounter, h.Tags, h.Notes }),
                        Dailies = snapshot.Dailies.Select(d => new { d.Id, d.Title, d.IsCompleted, d.Counter, d.Tags, d.Notes }),
                        Todos = snapshot.Todos.Select(t => new { t.Id, t.Title, t.IsCompleted, DueDate = t.TodoDueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Tags, t.Notes })
                    };
                    exec.Result = JsonSerializer.Serialize(items, Json);
                    exec.IsSuccess = true;
                    break;
                }

            case "get_archived":
                {
                    var limit = 200;
                    if (root.TryGetProperty("limit", out var limitProp)
                        && limitProp.ValueKind == JsonValueKind.Number
                        && limitProp.TryGetInt32(out var requested))
                    {
                        limit = Math.Clamp(requested, 1, BoardPersistenceService.SnapshotMaxLimit);
                    }

                    var archived = await boards.GetArchivedSnapshotAsync(userId, limit, cancellationToken);
                    var items = new
                    {
                        Habits = archived.Habits.Select(h => new { h.Id, h.Title, h.Counter, h.NegativeCounter, h.Tags, h.Notes }),
                        Dailies = archived.Dailies.Select(d => new { d.Id, d.Title, d.IsCompleted, d.Counter, d.Tags, d.Notes }),
                        Todos = archived.Todos.Select(t => new { t.Id, t.Title, t.IsCompleted, DueDate = t.TodoDueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Tags, t.Notes })
                    };
                    exec.Result = JsonSerializer.Serialize(items, Json);
                    exec.IsSuccess = true;
                    break;
                }

            case "create_item":
                {
                    var sectionStr = root.TryGetProperty("section", out var s) ? s.GetString() : "Todo";
                    var title = root.TryGetProperty("title", out var t) ? t.GetString() : string.Empty;
                    var notes = root.TryGetProperty("notes", out var n) ? n.GetString() : null;
                    var tags = root.TryGetProperty("tags", out var tg) ? tg.GetString() : null;
                    var dueDateStr = root.TryGetProperty("dueDate", out var d) ? d.GetString() : null;

                    if (string.IsNullOrWhiteSpace(title))
                    {
                        exec.Result = "Error: title is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!ToolInputRules.TryParseSection(sectionStr, out var section))
                    {
                        exec.Result = $"Error: unknown section '{sectionStr}'. Use Habit, Daily, or Todo.";
                        exec.IsSuccess = false;
                        break;
                    }

                    DateOnly? parsedDate = null;
                    if (!string.IsNullOrWhiteSpace(dueDateStr))
                    {
                        if (!ToolInputRules.TryParseIsoDate(dueDateStr, out var dt))
                        {
                            exec.Result = "Error: dueDate must be yyyy-MM-dd.";
                            exec.IsSuccess = false;
                            break;
                        }

                        parsedDate = dt;
                    }

                    var created = await boards.CreateItemDetailedAsync(
                        userId,
                        section,
                        title.Trim(),
                        notes,
                        tags,
                        startOrDueDate: parsedDate,
                        itemId: null,
                        cancellationToken: cancellationToken);

                    exec.Result = $"Successfully created {section} '{created.Title}' with ID {created.Id}.";
                    exec.IsSuccess = true;
                    break;
                }

            case "create_items":
                {
                    if (!root.TryGetProperty("items", out var itemsArr) || itemsArr.ValueKind != JsonValueKind.Array)
                    {
                        exec.Result = "Error: 'items' array is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (itemsArr.GetArrayLength() > MaxCreateItemsBatch)
                    {
                        exec.Result = $"Error: at most {MaxCreateItemsBatch} items can be created at once.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var requested = itemsArr.EnumerateArray().ToList();

                    foreach (var el in requested)
                    {
                        var sStr = el.TryGetProperty("section", out var s) ? s.GetString() : "Todo";
                        if (!ToolInputRules.TryParseSection(sStr, out _))
                        {
                            exec.Result = $"Error: unknown section '{sStr}'. Use Habit, Daily, or Todo.";
                            exec.IsSuccess = false;
                            return;
                        }

                        if (el.TryGetProperty("dueDate", out var d)
                            && d.GetString() is { Length: > 0 } dateText
                            && !ToolInputRules.TryParseIsoDate(dateText, out _))
                        {
                            exec.Result = "Error: dueDate must be yyyy-MM-dd.";
                            exec.IsSuccess = false;
                            return;
                        }
                    }

                    var createdCount = 0;
                    var summaryList = new List<string>();
                    foreach (var el in requested)
                    {
                        var sStr = el.TryGetProperty("section", out var s) ? s.GetString() : "Todo";
                        var tStr = el.TryGetProperty("title", out var t) ? t.GetString() : string.Empty;
                        if (string.IsNullOrWhiteSpace(tStr))
                        {
                            continue;
                        }

                        var nStr = el.TryGetProperty("notes", out var n) ? n.GetString() : null;
                        var tgStr = el.TryGetProperty("tags", out var tg) ? tg.GetString() : null;
                        var dStr = el.TryGetProperty("dueDate", out var d) ? d.GetString() : null;

                        // Validated above. The fallback keeps the compiler satisfied.
                        _ = ToolInputRules.TryParseSection(sStr, out var sec);

                        DateOnly? dDate = null;
                        if (!string.IsNullOrWhiteSpace(dStr) && ToolInputRules.TryParseIsoDate(dStr, out var dt))
                        {
                            dDate = dt;
                        }

                        var item = await boards.CreateItemDetailedAsync(
                            userId,
                            sec,
                            tStr.Trim(),
                            nStr,
                            tgStr,
                            startOrDueDate: dDate,
                            itemId: null,
                            cancellationToken: cancellationToken);
                        summaryList.Add($"{sec}: '{item.Title}'");
                        createdCount++;
                    }

                    exec.Result = $"Successfully created {createdCount} items: {string.Join(", ", summaryList)}.";
                    exec.IsSuccess = createdCount > 0;
                    break;
                }

            case "toggle_item":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken) ?? BoardSection.Todo;
                    var result = await boards.ToggleItemAsync(userId, section, itemId, null, cancellationToken);
                    exec.Result = $"Item {itemId} toggled. IsCompleted: {result.Item switch { DailyItem daily => daily.IsCompleted, TodoItem todo => todo.IsCompleted, _ => (bool?)null }}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "habit_plus":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.IncrementHabitPlusAsync(userId, itemId, null, cancellationToken);
                    exec.Result = $"Habit incremented (+). New positive count: {(result.Item as HabitItem)?.Counter}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }

            case "habit_minus":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.IncrementHabitMinusAsync(userId, itemId, null, cancellationToken);
                    exec.Result = $"Habit decremented (-). New negative count: {(result.Item as HabitItem)?.NegativeCounter}.";
                    exec.IsSuccess = result.Status == BoardMutationStatus.Ok;
                    break;
                }
        }
    }
}
