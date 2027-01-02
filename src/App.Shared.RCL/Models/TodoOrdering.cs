namespace App.Shared.RCL.Models;

/// <summary>
/// Sort helpers for to-do list tabs.
/// </summary>
public static class TodoOrdering
{
    /// <summary>
    /// Display-order offset so dated to-dos sort after all undated items while sharing one drag/reorder space.
    /// </summary>
    public const double DatedSortOrderOffset = 1_000_000_000.0;

    /// <summary>Active tab: undated first, then manual order. Uses a unified display order for drag midpoints.</summary>
    public static IReadOnlyList<TodoItem> OrderForActiveTab(
        IEnumerable<TodoItem> items,
        Func<TodoItem, double?>? getSortOrder = null)
    {
        getSortOrder ??= static x => x.SortOrder;
        return [.. items
            .OrderBy(x => GetActiveDisplayOrder(x, getSortOrder))
            .ThenBy(x => x.Id)];
    }

    /// <summary>Scheduled tab: due date ascending. The caller filters to dated items only.</summary>
    public static IReadOnlyList<TodoItem> OrderForScheduledTab(IEnumerable<TodoItem> items)
    {
        return [.. items
            .OrderBy(x => x.TodoDueDate ?? DateOnly.MaxValue)
            .ThenBy(x => x.SortOrder ?? double.MaxValue)
            .ThenBy(x => x.Id)];
    }

    /// <summary>Maps stored <see cref="TodoItem.SortOrder"/> to the value used for Active-tab ordering and drag midpoints.</summary>
    public static double GetActiveDisplayOrder(TodoItem item, Func<TodoItem, double?> getSortOrder)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(getSortOrder);
        var order = getSortOrder(item) ?? double.MaxValue;
        return item.TodoDueDate.HasValue ? DatedSortOrderOffset + order : order;
    }

    /// <summary>Converts a display-order midpoint back to persisted <see cref="TodoItem.SortOrder"/>.</summary>
    public static double ToStoredSortOrder(TodoItem item, double displayOrder)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.TodoDueDate.HasValue ? displayOrder - DatedSortOrderOffset : displayOrder;
    }

    /// <summary>
    /// Midpoint sort order after a drop on the Active tab. Neighbours use the same ordering as <see cref="OrderForActiveTab"/>.
    /// </summary>
    public static double? ComputeMidpointSortOrderForActiveTab(
        IReadOnlyList<TodoItem> reordered,
        int insertAt,
        Func<TodoItem, double?> getSortOrder)
    {
        ArgumentNullException.ThrowIfNull(reordered);
        ArgumentNullException.ThrowIfNull(getSortOrder);
        var item = reordered[insertAt];
        var hasPrev = insertAt > 0;
        var prev = hasPrev ? reordered[insertAt - 1] : null;
        var next = insertAt < reordered.Count - 1 ? reordered[insertAt + 1] : null;
        var itemDated = item.TodoDueDate.HasValue;
        var prevDated = prev?.TodoDueDate.HasValue ?? false;
        var nextDated = next?.TodoDueDate.HasValue ?? false;

        // Undated item placed just above the dated block: step above previous undated neighbour.
        if (prev is { } prevItem && !itemDated && !prevDated && (next is null || nextDated))
        {
            return ToStoredSortOrder(item, GetActiveDisplayOrder(prevItem, getSortOrder) + 1.0);
        }

        // Dated item placed at the top of the dated block, directly under undated items.
        if (itemDated && hasPrev && !prevDated)
        {
            return ComputeTopOfDatedBlock(item, next, nextDated, getSortOrder);
        }

        // Undated at the very top, with no undated neighbour above.
        if (!itemDated && !hasPrev)
        {
            return ComputeTopOfUndatedBlock(reordered, next, nextDated, getSortOrder);
        }

        var displayMid = BoardItemReorder.ComputeMidpointSortOrder(
            reordered,
            insertAt,
            i => i is TodoItem todo ? GetActiveDisplayOrder(todo, getSortOrder) : null);
        return displayMid is null ? null : ToStoredSortOrder(item, displayMid.Value);
    }

    private static double ComputeTopOfDatedBlock(
        TodoItem item,
        TodoItem? next,
        bool nextDated,
        Func<TodoItem, double?> getSortOrder)
    {
        if (next is { } nextItem && nextDated)
        {
            var nextDisplay = GetActiveDisplayOrder(nextItem, getSortOrder);
            var midDisplay = nextDisplay > DatedSortOrderOffset
                ? (DatedSortOrderOffset + nextDisplay) / 2.0
                : nextDisplay - 1.0;
            return ToStoredSortOrder(item, midDisplay);
        }

        return ToStoredSortOrder(item, DatedSortOrderOffset + 1.0);
    }

    private static double ComputeTopOfUndatedBlock(
        IReadOnlyList<TodoItem> reordered,
        TodoItem? next,
        bool nextDated,
        Func<TodoItem, double?> getSortOrder)
    {
        if (next is { } nextItemTop && !nextDated)
        {
            return ToStoredSortOrder(nextItemTop, GetActiveDisplayOrder(nextItemTop, getSortOrder) - 1.0);
        }

        return BoardItemReorder.SortOrderForNewItem(
            reordered.Where(x => !x.TodoDueDate.HasValue).Min(getSortOrder));
    }
}
