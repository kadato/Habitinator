using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Tooling;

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
            case BoardToolCatalog.Names.GetBoardSummary:
                await RunBoardSummaryAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.GetSnapshot:
                await RunSnapshotAsync(userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.GetArchived:
                await RunArchivedSnapshotAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.CreateItem:
                await RunCreateItemAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.CreateItems:
                await RunCreateItemsAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.ToggleItem:
                await RunToggleItemAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.HabitPlus:
                await RunHabitPlusAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.HabitMinus:
                await RunHabitMinusAsync(root, userId, exec, cancellationToken);
                break;
        }
    }

    private async Task RunBoardSummaryAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var snapshot = await boards.GetSnapshotAsync(userId, 200, cancellationToken);
        var today = await boards.TodayAsync(userId, cancellationToken);
        var format = root.TryGetProperty("format", out var formatProp) ? formatProp.GetString() : "markdown";

        exec.Result = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            ? BuildBoardSummaryJson(snapshot, today)
            : BuildBoardSummaryMarkdown(snapshot, today);
        exec.IsSuccess = true;
    }

    private static string BuildBoardSummaryJson(BoardSnapshot snapshot, DateOnly today)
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
        return JsonSerializer.Serialize(summaryObj, Json);
    }

    private static string BuildBoardSummaryMarkdown(BoardSnapshot snapshot, DateOnly today)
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

        return sb.ToString();
    }

    private async Task RunSnapshotAsync(
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var snapshot = await boards.GetSnapshotAsync(userId, 200, cancellationToken);
        exec.Result = SerializeSnapshot(snapshot);
        exec.IsSuccess = true;
    }

    private async Task RunArchivedSnapshotAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var archived = await boards.GetArchivedSnapshotAsync(userId, ReadArchivedLimit(root), cancellationToken);
        exec.Result = SerializeSnapshot(archived);
        exec.IsSuccess = true;
    }

    private static string SerializeSnapshot(BoardSnapshot snapshot) =>
        JsonSerializer.Serialize(new
        {
            Habits = snapshot.Habits.Select(h => new { h.Id, h.Title, h.Counter, h.NegativeCounter, h.Tags, h.Notes }),
            Dailies = snapshot.Dailies.Select(d => new { d.Id, d.Title, d.IsCompleted, d.Counter, d.Tags, d.Notes }),
            Todos = snapshot.Todos.Select(t => new { t.Id, t.Title, t.IsCompleted, DueDate = t.TodoDueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), t.Tags, t.Notes })
        }, Json);

    private static int ReadArchivedLimit(JsonElement root)
    {
        if (root.TryGetProperty("limit", out var limitProp)
            && limitProp.ValueKind == JsonValueKind.Number
            && limitProp.TryGetInt32(out var requested))
        {
            return Math.Clamp(requested, 1, BoardPersistenceService.SnapshotMaxLimit);
        }

        return 200;
    }

    private async Task RunCreateItemAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var sectionText = root.TryGetProperty("section", out var sectionProp) ? sectionProp.GetString() : "Todo";
        var title = root.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : string.Empty;
        var notes = root.TryGetProperty("notes", out var notesProp) ? notesProp.GetString() : null;
        var tags = root.TryGetProperty("tags", out var tagsProp) ? tagsProp.GetString() : null;
        var dueDateText = root.TryGetProperty("dueDate", out var dueDateProp) ? dueDateProp.GetString() : null;

        if (string.IsNullOrWhiteSpace(title))
        {
            exec.Result = "Error: title is required.";
            exec.IsSuccess = false;
            return;
        }

        if (!ToolInputRules.TryParseSection(sectionText, out var section))
        {
            exec.Result = $"Error: unknown section '{sectionText}'. Use Habit, Daily, or Todo.";
            exec.IsSuccess = false;
            return;
        }

        DateOnly? dueDate = null;
        if (!string.IsNullOrWhiteSpace(dueDateText))
        {
            if (!ToolInputRules.TryParseIsoDate(dueDateText, out var parsedDue))
            {
                exec.Result = "Error: dueDate must be yyyy-MM-dd.";
                exec.IsSuccess = false;
                return;
            }

            dueDate = parsedDue;
        }

        var created = await boards.CreateItemDetailedAsync(
            userId,
            section,
            title.Trim(),
            notes,
            tags,
            startOrDueDate: dueDate,
            itemId: null,
            cancellationToken: cancellationToken);

        exec.Result = $"Successfully created {section} '{created.Title}' with ID {created.Id}.";
        exec.IsSuccess = true;
    }

    private async Task RunCreateItemsAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!root.TryGetProperty("items", out var itemsArray) || itemsArray.ValueKind != JsonValueKind.Array)
        {
            exec.Result = "Error: 'items' array is required.";
            exec.IsSuccess = false;
            return;
        }

        if (itemsArray.GetArrayLength() > MaxCreateItemsBatch)
        {
            exec.Result = $"Error: at most {MaxCreateItemsBatch} items can be created at once.";
            exec.IsSuccess = false;
            return;
        }

        var requested = itemsArray.EnumerateArray().ToList();
        if (requested.Count == 0)
        {
            exec.Result = "Error: 'items' array must contain at least one item.";
            exec.IsSuccess = false;
            return;
        }

        var validationError = ValidateCreateItems(requested);
        if (validationError is not null)
        {
            exec.Result = validationError;
            exec.IsSuccess = false;
            return;
        }

        var (createdCount, summary) = await CreateRequestedItemsAsync(userId, requested, cancellationToken);
        exec.Result = $"Successfully created {createdCount} items: {string.Join(", ", summary)}.";
        exec.IsSuccess = createdCount > 0;
    }

    /// <summary>Checks every batch entry before the first write so a bad row creates nothing.</summary>
    private static string? ValidateCreateItems(List<JsonElement> requested)
    {
        foreach (var element in requested)
        {
            var title = element.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : string.Empty;
            if (string.IsNullOrWhiteSpace(title))
            {
                return "Error: title is required.";
            }

            var sectionText = element.TryGetProperty("section", out var sectionProp) ? sectionProp.GetString() : "Todo";
            if (!ToolInputRules.TryParseSection(sectionText, out _))
            {
                return $"Error: unknown section '{sectionText}'. Use Habit, Daily, or Todo.";
            }

            if (element.TryGetProperty("dueDate", out var dueProp)
                && dueProp.GetString() is { Length: > 0 } dueText
                && !ToolInputRules.TryParseIsoDate(dueText, out _))
            {
                return "Error: dueDate must be yyyy-MM-dd.";
            }
        }

        return null;
    }

    private async Task<(int CreatedCount, List<string> Summary)> CreateRequestedItemsAsync(
        Guid userId,
        List<JsonElement> requested,
        CancellationToken cancellationToken)
    {
        var summary = new List<string>();
        foreach (var element in requested)
        {
            summary.Add(await CreateRequestedItemAsync(userId, element, cancellationToken));
        }

        return (summary.Count, summary);
    }

    private async Task<string> CreateRequestedItemAsync(
        Guid userId,
        JsonElement element,
        CancellationToken cancellationToken)
    {
        var title = element.TryGetProperty("title", out var titleProp)
            ? titleProp.GetString() ?? string.Empty
            : string.Empty;
        var sectionText = element.TryGetProperty("section", out var sectionProp) ? sectionProp.GetString() : "Todo";
        var notes = element.TryGetProperty("notes", out var notesProp) ? notesProp.GetString() : null;
        var tags = element.TryGetProperty("tags", out var tagsProp) ? tagsProp.GetString() : null;
        var dueDateText = element.TryGetProperty("dueDate", out var dueDateProp) ? dueDateProp.GetString() : null;

        // Validated above. The fallback keeps the compiler satisfied.
        _ = ToolInputRules.TryParseSection(sectionText, out var section);

        DateOnly? dueDate = null;
        if (!string.IsNullOrWhiteSpace(dueDateText) && ToolInputRules.TryParseIsoDate(dueDateText, out var parsedDue))
        {
            dueDate = parsedDue;
        }

        var item = await boards.CreateItemDetailedAsync(
            userId,
            section,
            title.Trim(),
            notes,
            tags,
            startOrDueDate: dueDate,
            itemId: null,
            cancellationToken: cancellationToken);
        return $"{section}: '{item.Title}'";
    }

    private async Task RunToggleItemAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = "Error: valid itemId GUID is required.";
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

        if (section == BoardSection.Habit)
        {
            exec.Result = $"Error: item {itemId} is a habit. Use habit_plus or habit_minus.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.ToggleItemAsync(userId, section.Value, itemId, null, cancellationToken);
        if (result.Status != BoardMutationStatus.Ok || result.Item is null)
        {
            exec.Result = result.Status == BoardMutationStatus.NotFound
                ? $"Error: item {itemId} not found."
                : $"Error: item {itemId} returned {result.Status}.";
            exec.IsSuccess = false;
            return;
        }

        exec.Result = $"Item {itemId} toggled. IsCompleted: {result.Item switch { DailyItem daily => daily.IsCompleted, TodoItem todo => todo.IsCompleted, _ => (bool?)null }}.";
        exec.IsSuccess = true;
    }

    private async Task RunHabitPlusAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = "Error: valid itemId GUID is required.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.IncrementHabitPlusAsync(userId, itemId, null, cancellationToken);
        if (result.Status != BoardMutationStatus.Ok || result.Item is not HabitItem habit)
        {
            exec.Result = result.Status == BoardMutationStatus.NotFound
                ? $"Error: habit {itemId} not found."
                : $"Error: habit {itemId} returned {result.Status}.";
            exec.IsSuccess = false;
            return;
        }

        exec.Result = $"Habit incremented (+). New positive count: {habit.Counter}.";
        exec.IsSuccess = true;
    }

    private async Task RunHabitMinusAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemId(root, out var itemId))
        {
            exec.Result = "Error: valid itemId GUID is required.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.IncrementHabitMinusAsync(userId, itemId, null, cancellationToken);
        if (result.Status != BoardMutationStatus.Ok || result.Item is not HabitItem habit)
        {
            exec.Result = result.Status == BoardMutationStatus.NotFound
                ? $"Error: habit {itemId} not found."
                : $"Error: habit {itemId} returned {result.Status}.";
            exec.IsSuccess = false;
            return;
        }

        exec.Result = $"Habit decremented (-). New negative count: {habit.NegativeCounter}.";
        exec.IsSuccess = true;
    }
}
