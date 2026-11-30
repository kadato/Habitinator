using System.ComponentModel;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class ChecklistTools(BoardPersistenceService boards, IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.GetChecklist, Title = "Get checklist", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads the checklist subtasks of a habit, daily, or todo. Returns an empty list when it has none. Throws when the item is missing.")]
    public async Task<IReadOnlyList<DailyChecklistItem>> GetChecklist(
        [Description("Item id.")] Guid itemId,
        [Description("Section of the item. Optional; auto-detected if omitted.")] BoardSection? section = null,
        CancellationToken cancellationToken = default)
    {
        _ = section; // Board ids are globally unique.
        var current = await LoadItem(itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        return DailyChecklistJson.Parse(current.ChecklistJson);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.AddChecklistItem, Title = "Add checklist item", OpenWorld = true, Destructive = false)]
    [Description("Adds one subtask to the checklist of a habit, daily, or todo. Returns the updated checklist.")]
    public async Task<IReadOnlyList<DailyChecklistItem>> AddChecklistItem(
        [Description("Item id.")] Guid itemId,
        [Description("Subtask text, 1 to 500 chars.")] string text,
        [Description("Section of the item. Optional; auto-detected if omitted.")] BoardSection? section = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await LoadItem(itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var resolvedSection = section ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var items = DailyChecklistJson.Parse(current.ChecklistJson).ToList();
        items.Add(new DailyChecklistItem(Guid.NewGuid(), McpInput.CleanChecklistText(text), false));
        return await SaveChecklistAsync(userId, resolvedSection, itemId, current, items, cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.SetChecklistItemDone, Title = "Set checklist item done", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Checks or unchecks one subtask. Returns the updated checklist.")]
    public async Task<IReadOnlyList<DailyChecklistItem>> SetChecklistItemDone(
        [Description("Item id.")] Guid itemId,
        [Description("Subtask id.")] Guid checklistItemId,
        [Description("True to check, false to uncheck.")] bool done,
        [Description("Section of the item. Optional; auto-detected if omitted.")] BoardSection? section = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await LoadItem(itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var resolvedSection = section ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var items = DailyChecklistJson.Parse(current.ChecklistJson).ToList();
        var index = items.FindIndex(x => x.Id == checklistItemId);
        if (index < 0)
        {
            throw new McpFieldException(nameof(checklistItemId),
                $"no subtask found with id {checklistItemId:D}. Read the checklist with get_checklist first.");
        }

        items[index] = items[index] with { IsDone = done };
        return await SaveChecklistAsync(userId, resolvedSection, itemId, current, items, cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.RemoveChecklistItem, Title = "Remove checklist item", OpenWorld = true, Destructive = false)]
    [Description("Removes one subtask from the checklist. Returns the updated checklist.")]
    public async Task<IReadOnlyList<DailyChecklistItem>> RemoveChecklistItem(
        [Description("Item id.")] Guid itemId,
        [Description("Subtask id.")] Guid checklistItemId,
        [Description("Section of the item. Optional; auto-detected if omitted.")] BoardSection? section = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await LoadItem(itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var resolvedSection = section ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var items = DailyChecklistJson.Parse(current.ChecklistJson).ToList();
        if (items.RemoveAll(x => x.Id == checklistItemId) == 0)
        {
            throw new McpFieldException(nameof(checklistItemId),
                $"no subtask found with id {checklistItemId:D}. Read the checklist with get_checklist first.");
        }

        return await SaveChecklistAsync(userId, resolvedSection, itemId, current, items, cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.SetChecklist, Title = "Set checklist", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Replaces the whole checklist. Accepts a JSON string or a native array of {text, isDone} objects. An empty array clears it. Returns the updated checklist.")]
    public async Task<IReadOnlyList<DailyChecklistItem>> SetChecklist(
        [Description("Item id.")] Guid itemId,
        [Description("Checklist as a JSON string like [{\"text\":\"Buy milk\",\"isDone\":false}] or a native array of {text, isDone} objects.")]
        string json,
        [Description("Section of the item. Optional; auto-detected if omitted.")] BoardSection? section = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await LoadItem(itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        var resolvedSection = section ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken)
            ?? throw new McpProtocolException($"Item {itemId:D} not found. Check if it is archived using get_archived or search_items.", McpErrorCode.InvalidParams);
        List<ChecklistEditRow> rows;
        try
        {
            rows = JsonSerializer.Deserialize<List<ChecklistEditRow>>(json, App.Shared.RCL.Services.JsonDefaults.Api) ?? [];
        }
        catch (JsonException)
        {
            throw new McpFieldException("json",
                $"expected a JSON string or an array of {{text, isDone}} (max 8000 chars), got {McpInput.PreviewReceived(json)}.");
        }

        var items = rows
            .Select(r => new DailyChecklistItem(Guid.NewGuid(), McpInput.CleanChecklistText(r.Text), r.IsDone))
            .ToList();
        return await SaveChecklistAsync(userId, resolvedSection, itemId, current, items, cancellationToken);
    }

    private async Task<BoardItem?> LoadItem(Guid itemId, CancellationToken cancellationToken)
    {
        var userId = McpUser.RequireId(http);
        return await boards.GetItemAsync(userId, itemId, cancellationToken);
    }

    private async Task<IReadOnlyList<DailyChecklistItem>> SaveChecklistAsync(
        Guid userId,
        BoardSection section,
        Guid itemId,
        BoardItem current,
        List<DailyChecklistItem> items,
        CancellationToken cancellationToken)
    {
        var json = DailyChecklistJson.Serialize(items);
        if (json is not null && json.Length > McpInput.MaxChecklistLength)
        {
            throw new McpFieldException("json",
                $"expected 8000 chars or fewer, got {json.Length} chars.");
        }

        BoardItem? updated = current switch
        {
            HabitItem habit when section == BoardSection.Habit => (await boards.UpdateHabitAsync(
                userId, itemId, UpdateHabitArgs.From(habit) with { ChecklistJson = json }, cancellationToken)).Item,
            DailyItem daily when section == BoardSection.Daily => (await boards.UpdateDailyAsync(
                userId, itemId, UpdateDailyArgs.From(daily) with { ChecklistJson = json }, cancellationToken)).Item,
            TodoItem todo when section == BoardSection.Todo => (await boards.UpdateTodoAsync(
                userId, itemId, UpdateTodoArgs.From(todo) with { ChecklistJson = json }, cancellationToken)).Item,
            _ => null
        };
        return updated is null ? [] : DailyChecklistJson.Parse(updated.ChecklistJson);
    }

    private sealed record ChecklistEditRow(string Text, bool IsDone = false);
}
