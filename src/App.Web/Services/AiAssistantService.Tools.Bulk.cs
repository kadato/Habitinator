using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Tooling;

namespace App.Web.Services;

/// <summary>List tools: batch toggle, reorder, bulk archive and unarchive, and tag rename.</summary>
public sealed partial class AiAssistantService
{
    private async Task ExecuteBulkToolAsync(
        string toolName,
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        switch (toolName)
        {
            case BoardToolCatalog.Names.BatchToggleItems:
                await RunBatchToggleItemsAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.ReorderItem:
                await RunReorderItemAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.BulkArchive:
                await RunBulkArchiveAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.BulkUnarchive:
                await RunBulkUnarchiveAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.RenameTag:
                await RunRenameTagAsync(root, userId, exec, cancellationToken);
                break;
        }
    }

    private async Task RunBatchToggleItemsAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemIds(root, out var itemIds, out var idsError))
        {
            exec.Result = idsError;
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadToggleSection(root, out var fixedSection, out var sectionError))
        {
            exec.Result = sectionError;
            exec.IsSuccess = false;
            return;
        }

        var (toggled, failure) = await ToggleItemsAsync(userId, itemIds, fixedSection, cancellationToken);
        exec.Result = DescribeToggleOutcome(toggled, itemIds.Count, failure);
        exec.IsSuccess = failure is null;
    }

    /// <summary>Reads the optional section that pins a batch toggle to one list.</summary>
    private static bool TryReadToggleSection(JsonElement root, out BoardSection? section, out string error)
    {
        section = null;
        error = string.Empty;
        if (!root.TryGetProperty("section", out var sectionProp) || sectionProp.ValueKind != JsonValueKind.String)
        {
            return true;
        }

        if (!ToolInputRules.TryParseSection(sectionProp.GetString(), out var parsedSection))
        {
            error = $"Error: unknown section '{sectionProp.GetString()}'. Use Daily or Todo.";
            return false;
        }

        if (parsedSection == BoardSection.Habit)
        {
            error = "Error: habits cannot be toggled. Use habit_plus or habit_minus.";
            return false;
        }

        section = parsedSection;
        return true;
    }

    /// <summary>
    ///     Toggles each id in order, stops at the first failure, and returns the completed
    ///     part so the caller can report how far it got.
    /// </summary>
    private async Task<(List<string> Toggled, string? Failure)> ToggleItemsAsync(
        Guid userId,
        List<Guid> itemIds,
        BoardSection? fixedSection,
        CancellationToken cancellationToken)
    {
        List<string> toggled = [];
        foreach (var itemId in itemIds)
        {
            var section = fixedSection ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
            if (section is null)
            {
                return (toggled, $"item {itemId} not found");
            }

            if (section == BoardSection.Habit)
            {
                return (toggled, $"item {itemId} is a habit. Use habit_plus or habit_minus.");
            }

            var result = await boards.ToggleItemAsync(userId, section.Value, itemId, null, cancellationToken);
            if (result.Status != BoardMutationStatus.Ok || result.Item is null)
            {
                return (toggled, $"item {itemId} returned {result.Status}");
            }

            toggled.Add($"'{result.Item.Title}' ({DescribeToggleState(result.Item)})");
        }

        return (toggled, null);
    }

    private static string DescribeToggleState(BoardItem item) => item switch
    {
        DailyItem daily => daily.IsCompleted ? "done" : "open",
        TodoItem todo => todo.IsCompleted ? "done" : "open",
        _ => "unknown"
    };

    private static string DescribeToggleOutcome(List<string> toggled, int requestedCount, string? failure)
    {
        if (failure is null)
        {
            return $"Toggled {toggled.Count} items: {string.Join(", ", toggled)}.";
        }

        return toggled.Count == 0
            ? $"Error: {failure}."
            : $"Toggled {toggled.Count} of {requestedCount} items: {string.Join(", ", toggled)}. Stopped at {failure}.";
    }

    private async Task RunReorderItemAsync(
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

        if (!root.TryGetProperty("position", out var positionProp)
            || positionProp.ValueKind != JsonValueKind.Number
            || !positionProp.TryGetInt32(out var position))
        {
            exec.Result = "Error: position must be a zero-based integer.";
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadReorderSection(root, out var requestedSection, out var sectionError))
        {
            exec.Result = sectionError;
            exec.IsSuccess = false;
            return;
        }

        var section = requestedSection ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
        if (section is null)
        {
            exec.Result = $"Error: item {itemId} not found.";
            exec.IsSuccess = false;
            return;
        }

        var result = await boards.ReorderItemAsync(userId, section.Value, itemId, position, cancellationToken);
        if (result.Status != BoardMutationStatus.Ok || result.Item is null)
        {
            exec.Result = result.Status == BoardMutationStatus.NotFound
                ? $"Error: item {itemId} is not on the active {section} list."
                : $"Error: item {itemId} returned {result.Status}.";
            exec.IsSuccess = false;
            return;
        }

        exec.Result = $"Moved '{result.Item.Title}' to position {position} in {section}.";
        exec.IsSuccess = true;
    }

    /// <summary>Reads the optional section that tells reorder where the item lives.</summary>
    private static bool TryReadReorderSection(JsonElement root, out BoardSection? section, out string error)
    {
        section = null;
        error = string.Empty;
        if (!root.TryGetProperty("section", out var sectionProp) || sectionProp.ValueKind != JsonValueKind.String)
        {
            return true;
        }

        if (!ToolInputRules.TryParseSection(sectionProp.GetString(), out var parsedSection))
        {
            error = $"Error: unknown section '{sectionProp.GetString()}'. Use Habit, Daily, or Todo.";
            return false;
        }

        section = parsedSection;
        return true;
    }

    private async Task RunBulkArchiveAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemIds(root, out var itemIds, out var idsError))
        {
            exec.Result = idsError;
            exec.IsSuccess = false;
            return;
        }

        if (itemIds.Count > MaxUnconfirmedArchiveItems)
        {
            await RequestArchiveConfirmationAsync(userId, itemIds, exec, cancellationToken);
            return;
        }

        try
        {
            var updated = await boards.BulkArchiveAsync(userId, itemIds, cancellationToken);
            exec.Result = $"Archived {updated.Count} items: {SummarizeTitles(updated)}.";
            exec.IsSuccess = true;
        }
        catch (KeyNotFoundException ex)
        {
            exec.Result = $"Error: {ex.Message}. Nothing was archived.";
            exec.IsSuccess = false;
        }
    }

    /// <summary>
    ///     A large archive waits for the user's button, not the model's promise.
    ///     The signed token carries the exact ids, so the client cannot widen it.
    /// </summary>
    private async Task RequestArchiveConfirmationAsync(
        Guid userId,
        List<Guid> itemIds,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var snapshot = await boards.GetSnapshotAsync(userId, BoardPersistenceService.SnapshotMaxLimit, cancellationToken);
        var byId = snapshot.Habits
            .Concat<BoardItem>(snapshot.Dailies)
            .Concat(snapshot.Todos)
            .ToDictionary(item => item.Id);
        var titles = new List<string>(itemIds.Count);
        foreach (var itemId in itemIds)
        {
            if (!byId.TryGetValue(itemId, out var item))
            {
                exec.Result = $"Error: item {itemId} is not on the active board. Nothing was archived.";
                exec.IsSuccess = false;
                return;
            }

            titles.Add(item.Title);
        }

        exec.Result = $"Confirmation required: archiving {itemIds.Count} items ({SummarizeTitles(titles)}) " +
            "has not happened. The user must press Confirm archive in the tool card. Do not retry this call.";
        exec.IsSuccess = true;
        exec.ConfirmationToken = bulkArchiveConfirmations.CreateToken(userId, itemIds);
        exec.ConfirmationPrompt = $"Archive {itemIds.Count} items? {SummarizeTitles(titles, 4)}. " +
            "They will hide from the active board.";
    }

    private async Task RunBulkUnarchiveAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        if (!TryReadItemIds(root, out var itemIds, out var idsError))
        {
            exec.Result = idsError;
            exec.IsSuccess = false;
            return;
        }

        try
        {
            var updated = await boards.BulkUnarchiveAsync(userId, itemIds, cancellationToken);
            exec.Result = $"Restored {updated.Count} items: {SummarizeTitles(updated)}.";
            exec.IsSuccess = true;
        }
        catch (KeyNotFoundException ex)
        {
            exec.Result = $"Error: {ex.Message}. Nothing was restored.";
            exec.IsSuccess = false;
        }
    }

    private async Task RunRenameTagAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var oldTag = root.TryGetProperty("oldTag", out var oldProp) ? oldProp.GetString() : null;
        var newTag = root.TryGetProperty("newTag", out var newProp) ? newProp.GetString() : null;
        if (string.IsNullOrWhiteSpace(oldTag) || string.IsNullOrWhiteSpace(newTag))
        {
            exec.Result = "Error: oldTag and newTag must both be non-empty.";
            exec.IsSuccess = false;
            return;
        }

        var count = await boards.RenameTagAsync(userId, oldTag.Trim(), newTag.Trim(), cancellationToken);
        exec.Result = count == 0
            ? $"No items carried the tag '{oldTag.Trim()}'."
            : $"Renamed tag '{oldTag.Trim()}' to '{newTag.Trim()}' on {count} items.";
        exec.IsSuccess = true;
    }

    /// <summary>
    ///     Reads a non-empty, duplicate-free <c>itemIds</c> array. The cap keeps one model turn
    ///     from rewriting the whole board, and the dedupe stops a repeated id from toggling twice.
    /// </summary>
    private static bool TryReadItemIds(JsonElement root, out List<Guid> itemIds, out string error)
    {
        itemIds = [];
        error = string.Empty;
        if (!root.TryGetProperty("itemIds", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            error = "Error: 'itemIds' must be an array of item GUIDs.";
            return false;
        }

        if (array.GetArrayLength() == 0)
        {
            error = "Error: 'itemIds' must contain at least one item id.";
            return false;
        }

        if (array.GetArrayLength() > MaxBulkItems)
        {
            error = $"Error: at most {MaxBulkItems} items can be changed at once.";
            return false;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String || !Guid.TryParse(element.GetString(), out var itemId))
            {
                error = $"Error: '{element}' is not a valid item GUID.";
                return false;
            }

            if (!itemIds.Contains(itemId))
            {
                itemIds.Add(itemId);
            }
        }

        return true;
    }

    private static string SummarizeTitles(IReadOnlyList<BoardItem> items, int max = 10)
    {
        var titles = string.Join(", ", items.Take(max).Select(item => $"'{item.Title}'"));
        return items.Count > max ? $"{titles} and {items.Count - max} more" : titles;
    }

    private static string SummarizeTitles(List<string> titles, int max = 10)
    {
        var summary = string.Join(", ", titles.Take(max).Select(title => $"'{title}'"));
        return titles.Count > max ? $"{summary} and {titles.Count - max} more" : summary;
    }
}
