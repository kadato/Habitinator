using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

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
            case "batch_toggle_items":
                {
                    if (!TryReadItemIds(root, out var itemIds, out var idsError))
                    {
                        exec.Result = idsError;
                        exec.IsSuccess = false;
                        break;
                    }

                    BoardSection? fixedSection = null;
                    if (root.TryGetProperty("section", out var sectionProp) && sectionProp.ValueKind == JsonValueKind.String)
                    {
                        if (!ToolInputRules.TryParseSection(sectionProp.GetString(), out var parsedSection))
                        {
                            exec.Result = $"Error: unknown section '{sectionProp.GetString()}'. Use Daily or Todo.";
                            exec.IsSuccess = false;
                            break;
                        }

                        if (parsedSection == BoardSection.Habit)
                        {
                            exec.Result = "Error: habits cannot be toggled. Use habit_plus or habit_minus.";
                            exec.IsSuccess = false;
                            break;
                        }

                        fixedSection = parsedSection;
                    }

                    List<string> toggled = [];
                    string? failure = null;
                    foreach (var itemId in itemIds)
                    {
                        var section = fixedSection ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                        if (section is null)
                        {
                            failure = $"item {itemId} not found";
                            break;
                        }

                        if (section == BoardSection.Habit)
                        {
                            failure = $"item {itemId} is a habit; use habit_plus or habit_minus";
                            break;
                        }

                        var result = await boards.ToggleItemAsync(userId, section.Value, itemId, null, cancellationToken);
                        if (result.Status != BoardMutationStatus.Ok || result.Item is null)
                        {
                            failure = $"item {itemId} returned {result.Status}";
                            break;
                        }

                        var state = result.Item switch
                        {
                            DailyItem daily => daily.IsCompleted ? "done" : "open",
                            TodoItem todo => todo.IsCompleted ? "done" : "open",
                            _ => "unknown"
                        };
                        toggled.Add($"'{result.Item.Title}' ({state})");
                    }

                    if (failure is not null)
                    {
                        exec.Result = toggled.Count == 0
                            ? $"Error: {failure}."
                            : $"Toggled {toggled.Count} of {itemIds.Count} items: {string.Join(", ", toggled)}. Stopped at {failure}.";
                        exec.IsSuccess = false;
                        break;
                    }

                    exec.Result = $"Toggled {toggled.Count} items: {string.Join(", ", toggled)}.";
                    exec.IsSuccess = true;
                    break;
                }

            case "reorder_item":
                {
                    var idStr = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : string.Empty;
                    if (!Guid.TryParse(idStr, out var itemId))
                    {
                        exec.Result = "Error: valid itemId GUID is required.";
                        exec.IsSuccess = false;
                        break;
                    }

                    if (!root.TryGetProperty("position", out var positionProp)
                        || positionProp.ValueKind != JsonValueKind.Number
                        || !positionProp.TryGetInt32(out var position))
                    {
                        exec.Result = "Error: position must be a zero-based integer.";
                        exec.IsSuccess = false;
                        break;
                    }

                    BoardSection? requestedSection = null;
                    if (root.TryGetProperty("section", out var sectionProp) && sectionProp.ValueKind == JsonValueKind.String)
                    {
                        if (!ToolInputRules.TryParseSection(sectionProp.GetString(), out var parsedSection))
                        {
                            exec.Result = $"Error: unknown section '{sectionProp.GetString()}'. Use Habit, Daily, or Todo.";
                            exec.IsSuccess = false;
                            break;
                        }

                        requestedSection = parsedSection;
                    }

                    var section = requestedSection ?? await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
                    if (section is null)
                    {
                        exec.Result = $"Error: item {itemId} not found.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var result = await boards.ReorderItemAsync(userId, section.Value, itemId, position, cancellationToken);
                    if (result.Status != BoardMutationStatus.Ok || result.Item is null)
                    {
                        exec.Result = result.Status == BoardMutationStatus.NotFound
                            ? $"Error: item {itemId} is not on the active {section} list."
                            : $"Error: item {itemId} returned {result.Status}.";
                        exec.IsSuccess = false;
                        break;
                    }

                    exec.Result = $"Moved '{result.Item.Title}' to position {position} in {section}.";
                    exec.IsSuccess = true;
                    break;
                }

            case "bulk_archive":
                {
                    if (!TryReadItemIds(root, out var itemIds, out var idsError))
                    {
                        exec.Result = idsError;
                        exec.IsSuccess = false;
                        break;
                    }

                    if (itemIds.Count > MaxUnconfirmedArchiveItems)
                    {
                        // A large archive waits for the user's button, not the model's promise.
                        // The signed token carries the exact ids, so the client cannot widen it.
                        var snapshot = await boards.GetSnapshotAsync(userId, BoardPersistenceService.SnapshotMaxLimit, cancellationToken);
                        var byId = snapshot.Habits
                            .Concat<BoardItem>(snapshot.Dailies)
                            .Concat(snapshot.Todos)
                            .ToDictionary(item => item.Id);
                        var titles = new List<string>(itemIds.Count);
                        Guid? missing = null;
                        foreach (var itemId in itemIds)
                        {
                            if (!byId.TryGetValue(itemId, out var item))
                            {
                                missing = itemId;
                                break;
                            }

                            titles.Add(item.Title);
                        }

                        if (missing is { } missingId)
                        {
                            exec.Result = $"Error: item {missingId} is not on the active board. Nothing was archived.";
                            exec.IsSuccess = false;
                            break;
                        }

                        exec.Result = $"Confirmation required: archiving {itemIds.Count} items ({SummarizeTitles(titles)}) " +
                            "has not happened. The user must press Confirm archive in the tool card. Do not retry this call.";
                        exec.IsSuccess = true;
                        exec.ConfirmationToken = bulkArchiveConfirmations.CreateToken(userId, itemIds);
                        exec.ConfirmationPrompt = $"Archive {itemIds.Count} items? {SummarizeTitles(titles, 4)}. " +
                            "They will hide from the active board.";
                        break;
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

                    break;
                }

            case "bulk_unarchive":
                {
                    if (!TryReadItemIds(root, out var itemIds, out var idsError))
                    {
                        exec.Result = idsError;
                        exec.IsSuccess = false;
                        break;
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

                    break;
                }

            case "rename_tag":
                {
                    var oldTag = root.TryGetProperty("oldTag", out var oldProp) ? oldProp.GetString() : null;
                    var newTag = root.TryGetProperty("newTag", out var newProp) ? newProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(oldTag) || string.IsNullOrWhiteSpace(newTag))
                    {
                        exec.Result = "Error: oldTag and newTag must both be non-empty.";
                        exec.IsSuccess = false;
                        break;
                    }

                    var count = await boards.RenameTagAsync(userId, oldTag.Trim(), newTag.Trim(), cancellationToken);
                    exec.Result = count == 0
                        ? $"No items carried the tag '{oldTag.Trim()}'."
                        : $"Renamed tag '{oldTag.Trim()}' to '{newTag.Trim()}' on {count} items.";
                    exec.IsSuccess = true;
                    break;
                }
        }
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
