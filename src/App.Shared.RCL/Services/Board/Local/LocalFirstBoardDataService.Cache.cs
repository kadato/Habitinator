#pragma warning disable CA1001 // DI singleton: owns the semaphore declared in the main partial and is never disposed by the container.
using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    /// <summary>
    ///     Keeps the cached snapshot warm across a single-item mutation. The board repaint
    ///     after every tap reads the snapshot again, so replacing one item here avoids a
    ///     full row read and remap on the render path. A path that can change more than
    ///     one row clears the cache instead.
    /// </summary>
    private void UpdateCachedSnapshotAfterMutation<T>(T result)
    {
        var cached = _cachedSnapshot;
        if (cached is null)
        {
            return;
        }

        if (result is BoardItem item)
        {
            _cachedSnapshot = cached with { Snapshot = PatchSnapshot(cached.Snapshot, item, cached.Today) };
            return;
        }

        // A null result is a no-op. A false delete found nothing to delete.
        if (result is null || result is bool deleted && !deleted)
        {
            return;
        }

        // Bulk, import, and delete paths can touch any row.
        _cachedSnapshot = null;
    }

    /// <summary>
    ///     Returns the snapshot with one item replaced, inserted, moved, or removed.
    ///     Ordering uses the same rules as <see cref="OrderRows" /> so a patched list is
    ///     indistinguishable from one read from the store.
    /// </summary>
    private static BoardSnapshot PatchSnapshot(BoardSnapshot snapshot, BoardItem item, DateOnly today)
    {
        var habits = Without(snapshot.Habits, item.Id);
        var dailies = Without(snapshot.Dailies, item.Id);
        var todos = Without(snapshot.Todos, item.Id);

        var effective = BoardItemMapper.WithLocalDay(item, today);
        if (effective.IsArchived)
        {
            return new BoardSnapshot(habits, dailies, todos);
        }

        return effective switch
        {
            HabitItem habit => new BoardSnapshot(SortHabits([.. habits, habit]), dailies, todos),
            DailyItem daily => new BoardSnapshot(habits, SortDailies([.. dailies, daily]), todos),
            TodoItem todo => new BoardSnapshot(habits, dailies, SortTodos([.. todos, todo])),
            _ => snapshot
        };
    }

    private static IReadOnlyList<T> Without<T>(IReadOnlyList<T> items, Guid id)
        where T : BoardItem
    {
        // Most patches touch one section. Return the other lists untouched so the
        // board can pass the same reference to the other columns and skip their rebuild.
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Id == id)
            {
                return [.. items.Where(x => x.Id != id)];
            }
        }

        return items;
    }

    private static List<HabitItem> SortHabits(List<HabitItem> items) =>
        [.. BoardOrdering.SortHabits(
            items,
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)];

    private static List<DailyItem> SortDailies(List<DailyItem> items) =>
        [.. BoardOrdering.SortDailies(
            items,
            x => x.IsCompleted,
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)];

    private static List<TodoItem> SortTodos(List<TodoItem> items) =>
        [.. BoardOrdering.SortTodos(
            items,
            x => x.IsCompleted,
            x => x.TodoDueDate,
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)];
}
