using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>
///     In-memory warm snapshot cache for <see cref="LocalFirstBoardDataService" />.
///     Maintains snapshots scoped by day and user, and patches single-item mutations in place
///     so UI repaints avoid re-reading and re-sorting every row from the local store.
/// </summary>
internal sealed class BoardSnapshotCache
{
    private volatile CachedBoardSnapshot? _current;

    private sealed record CachedBoardSnapshot(BoardSnapshot Snapshot, DateOnly Today, string UserKey);

    public bool TryGetForDay(DateOnly today, out BoardSnapshot? snapshot)
    {
        var cached = _current;
        if (cached is null || cached.Today != today)
        {
            snapshot = null;
            return false;
        }

        snapshot = cached.Snapshot;
        return true;
    }

    public bool TryGetWarm(string userKey, DateOnly today, out BoardSnapshot? snapshot)
    {
        var cached = _current;
        if (cached is not null
            && cached.Today == today
            && string.Equals(cached.UserKey, userKey, StringComparison.Ordinal))
        {
            snapshot = cached.Snapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    public void Set(BoardSnapshot snapshot, DateOnly today, string userKey) =>
        _current = new CachedBoardSnapshot(snapshot, today, userKey);

    public void Invalidate() => _current = null;

    public void RemoveItem(Guid id)
    {
        var cached = _current;
        if (cached is null)
        {
            return;
        }

        var snapshot = cached.Snapshot;
        var habits = Without(snapshot.Habits, id);
        var dailies = Without(snapshot.Dailies, id);
        var todos = Without(snapshot.Todos, id);
        if (ReferenceEquals(habits, snapshot.Habits)
            && ReferenceEquals(dailies, snapshot.Dailies)
            && ReferenceEquals(todos, snapshot.Todos))
        {
            return;
        }

        _current = cached with { Snapshot = new BoardSnapshot(habits, dailies, todos) };
    }

    public void RemoveItems(IEnumerable<Guid> ids)
    {
        var cached = _current;
        if (cached is null)
        {
            return;
        }

        var removeSet = ids as IReadOnlySet<Guid> ?? new HashSet<Guid>(ids);
        if (removeSet.Count == 0)
        {
            return;
        }

        var snapshot = cached.Snapshot;
        var habits = WithoutMany(snapshot.Habits, removeSet);
        var dailies = WithoutMany(snapshot.Dailies, removeSet);
        var todos = WithoutMany(snapshot.Todos, removeSet);
        if (ReferenceEquals(habits, snapshot.Habits)
            && ReferenceEquals(dailies, snapshot.Dailies)
            && ReferenceEquals(todos, snapshot.Todos))
        {
            return;
        }

        _current = cached with { Snapshot = new BoardSnapshot(habits, dailies, todos) };
    }

    public void UpdateAfterMutation<T>(T result)
    {
        var cached = _current;
        if (cached is null)
        {
            return;
        }

        if (result is BoardItem item)
        {
            _current = cached with { Snapshot = PatchSnapshot(cached.Snapshot, item, cached.Today) };
            return;
        }

        if (result is IReadOnlyList<BoardItem> items)
        {
            var next = cached.Snapshot;
            foreach (var entry in items)
            {
                next = PatchSnapshot(next, entry, cached.Today);
            }

            _current = cached with { Snapshot = next };
            return;
        }

        if (result is null || result is bool || result is int)
        {
            return;
        }

        _current = null;
    }

    private static IReadOnlyList<T> WithoutMany<T>(IReadOnlyList<T> items, IReadOnlySet<Guid> removeSet)
        where T : BoardItem
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (removeSet.Contains(items[i].Id))
            {
                return [.. items.Where(x => !removeSet.Contains(x.Id))];
            }
        }

        return items;
    }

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
