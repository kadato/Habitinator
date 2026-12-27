#pragma warning disable IDE0028, CA1859
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class BoardColumn
{
    private readonly Dictionary<Guid, double> _sortOrderOverrides = [];
    private readonly Dictionary<Guid, BoardItem> _optimisticOverrides = [];
    private readonly HashSet<Guid> _optimisticDeletions = [];
    private readonly Dictionary<Guid, BoardItem> _optimisticCreations = [];
    private readonly Dictionary<(OptimisticMutationKind Kind, Guid ItemId), int> _itemMutationVersions = [];
    private IReadOnlyList<BoardItem> _visibleCache = [];
    private List<BoardItem> _effectiveCache = [];
    private bool _cachesBuilt;
    private BoardSection? _lastSection;
    private bool? _lastSelectionMode;
    private HabitListFilter? _lastHabitFilter;
    private DailyListFilter? _lastDailyFilter;
    private TodoListFilter? _lastTodoFilter;
    private IReadOnlyDictionary<Guid, DateOnly> _overdueSinceByItemId = new Dictionary<Guid, DateOnly>();

    protected override void OnParametersSet()
    {
        RefreshLocalDay();

        // A parent render sets parameters on every pass, but most of them do not
        // change what the column shows. Rebuild only when an input that feeds the
        // caches changed. Each prune reads one dictionary built here instead of
        // walking the full item list per optimistic entry.
        var changed = PruneOptimisticState();

        if (!ReferenceEquals(_lastItemsForRefresh, Items) || Items.Count != _lastItemsCount)
        {
            _lastItemsForRefresh = Items;
            _lastItemsCount = Items.Count;
            changed = true;
        }

        if (_lastSection != Section
            || _lastSelectionMode != SelectionMode
            || _lastHabitFilter != _habitFilter
            || _lastDailyFilter != _dailyFilter
            || _lastTodoFilter != _todoFilter)
        {
            _lastSection = Section;
            _lastSelectionMode = SelectionMode;
            _lastHabitFilter = _habitFilter;
            _lastDailyFilter = _dailyFilter;
            _lastTodoFilter = _todoFilter;
            changed = true;
        }

        if (!_cachesBuilt || changed)
        {
            _needRefresh = true;
            RebuildCaches();
            _cachesBuilt = true;
        }
    }

    private void RebuildCaches()
    {
        var baseItems = Items
            .Where(x => !_optimisticDeletions.Contains(x.Id))
            .Select(x => _optimisticOverrides.TryGetValue(x.Id, out var o) ? o : x);
        var serverIds = new HashSet<Guid>([.. Items.Select(x => x.Id)]);
        var creations = _optimisticCreations.Values.Where(x => !serverIds.Contains(x.Id));
        _effectiveCache = [.. baseItems.Concat(creations)];
        // Selection mode hides the column filters, so show every item the board
        // filter passed through. Select all then matches what the user can see.
        _visibleCache = SelectionMode
            ? OrderBySort(_effectiveCache)
            : Section switch
            {
                BoardSection.Habit => OrderBySort(FilterHabits()),
                BoardSection.Daily => OrderBySort(FilterDailies()),
                BoardSection.Todo => [.. OrderTodos(FilterTodos())],
                _ => OrderBySort(_effectiveCache)
            };
    }

    private int CountOptimisticState() =>
        _sortOrderOverrides.Count + _optimisticOverrides.Count + _optimisticDeletions.Count + _optimisticCreations.Count;

    /// <summary>Drops overrides that match the server rows. Returns true when any were removed.</summary>
    private bool PruneOptimisticState()
    {
        if (CountOptimisticState() == 0)
        {
            return false;
        }

        Dictionary<Guid, BoardItem> byId = new(Items.Count);
        foreach (var item in Items)
        {
            byId[item.Id] = item;
        }

        var removed = PruneSortOrderOverrides(byId);
        removed |= PruneOptimisticOverrides(byId);
        removed |= PruneOptimisticDeletions(byId);
        removed |= PruneOptimisticCreations(byId);
        return removed;
    }

    private bool PruneSortOrderOverrides(Dictionary<Guid, BoardItem> byId)
    {
        if (_sortOrderOverrides.Count == 0)
        {
            return false;
        }

        List<Guid>? toRemove = null;
        foreach (var (id, pendingOrder) in _sortOrderOverrides)
        {
            if (!byId.TryGetValue(id, out var item)
                || (item.SortOrder is { } serverOrder && Math.Abs(serverOrder - pendingOrder) < 0.0001))
            {
                (toRemove ??= []).Add(id);
            }
        }

        if (toRemove is null)
        {
            return false;
        }

        foreach (var id in toRemove)
        {
            _sortOrderOverrides.Remove(id);
        }

        return true;
    }

    private bool PruneOptimisticOverrides(Dictionary<Guid, BoardItem> byId)
    {
        if (_optimisticOverrides.Count == 0)
        {
            return false;
        }

        List<Guid>? toRemove = null;
        foreach (var (id, overrideItem) in _optimisticOverrides)
        {
            if (!byId.TryGetValue(id, out var serverItem))
            {
                (toRemove ??= []).Add(id);
                continue;
            }

            var match = CommonMatches(serverItem, overrideItem) && Section switch
            {
                BoardSection.Habit => serverItem is HabitItem serverHabit && overrideItem is HabitItem overrideHabit
                    && serverHabit.Counter == overrideHabit.Counter
                    && serverHabit.NegativeCounter == overrideHabit.NegativeCounter
                    && serverHabit.TrackPlus == overrideHabit.TrackPlus
                    && serverHabit.TrackMinus == overrideHabit.TrackMinus
                    && serverHabit.ResetPeriod == overrideHabit.ResetPeriod,
                BoardSection.Daily => serverItem is DailyItem serverDaily && overrideItem is DailyItem overrideDaily
                    && serverDaily.DailyStartDate == overrideDaily.DailyStartDate
                    && serverDaily.DailyRepeat == overrideDaily.DailyRepeat
                    && serverDaily.DailyRepeatInterval == overrideDaily.DailyRepeatInterval
                    && serverDaily.DailyWeekdays == overrideDaily.DailyWeekdays
                    && serverDaily.DailyPostponedUntil == overrideDaily.DailyPostponedUntil
                    && serverDaily.DailyPostponedFrom == overrideDaily.DailyPostponedFrom
                    && serverDaily.DailySkippedOn == overrideDaily.DailySkippedOn,
                // The server increments the streak on completion, so Counter is not compared
                // here. Otherwise a server-corrected streak would keep the override around.
                BoardSection.Todo => serverItem is TodoItem serverTodo && overrideItem is TodoItem overrideTodo
                    && serverTodo.TodoDueDate == overrideTodo.TodoDueDate,
                _ => false
            };

            if (match)
            {
                (toRemove ??= []).Add(id);
            }
        }

        if (toRemove is null)
        {
            return false;
        }

        foreach (var id in toRemove)
        {
            _optimisticOverrides.Remove(id);
        }

        return true;
    }

    private static bool CommonMatches(BoardItem serverItem, BoardItem overrideItem)
    {
        var completedMatches = (serverItem, overrideItem) switch
        {
            (DailyItem serverDaily, DailyItem overrideDaily) => serverDaily.IsCompleted == overrideDaily.IsCompleted,
            (TodoItem serverTodo, TodoItem overrideTodo) => serverTodo.IsCompleted == overrideTodo.IsCompleted,
            _ => true
        };
        return completedMatches
               && serverItem.Title == overrideItem.Title
               && serverItem.Notes == overrideItem.Notes
               && serverItem.Tags == overrideItem.Tags
               && serverItem.ChecklistJson == overrideItem.ChecklistJson;
    }

    private bool PruneOptimisticDeletions(Dictionary<Guid, BoardItem> byId)
    {
        var stale = _optimisticDeletions.Where(id => !byId.ContainsKey(id)).ToArray();
        if (stale.Length == 0)
        {
            return false;
        }

        _optimisticDeletions.ExceptWith(stale);
        return true;
    }

    private bool PruneOptimisticCreations(Dictionary<Guid, BoardItem> byId)
    {
        var stale = _optimisticCreations.Keys.Where(byId.ContainsKey).ToArray();
        if (stale.Length == 0)
        {
            return false;
        }

        foreach (var id in stale)
        {
            _optimisticCreations.Remove(id);
        }

        return true;
    }

    private double GetInitialSortOrderForOptimisticCreation()
    {
        double? min = null;
        foreach (var item in EffectiveItems)
        {
            var order = GetEffectiveSortOrder(item);
            if (min is null || (order ?? double.MaxValue) < min)
            {
                min = order;
            }
        }

        return BoardItemReorder.SortOrderForNewItem(min);
    }

    private IEnumerable<BoardItem> EffectiveItems => _effectiveCache;

    private int EffectiveCount => _effectiveCache.Count;

    private void InvalidateVisibleCache()
    {
        RebuildCaches();
    }

    private IReadOnlyList<BoardItem> VisibleItems()
    {
        return _visibleCache;
    }

    private double? GetEffectiveSortOrder(BoardItem item) =>
        _sortOrderOverrides.TryGetValue(item.Id, out var order) ? order : item.SortOrder;

    private List<BoardItem> OrderBySort(IEnumerable<BoardItem> items) =>
        [.. items.OrderBy(x => GetEffectiveSortOrder(x) ?? double.MaxValue).ThenBy(x => x.Id)];

    private List<BoardItem> FilterHabits()
    {
        var habits = EffectiveItems.OfType<HabitItem>();
        return _habitFilter switch
        {
            HabitListFilter.Weak => [.. habits.Where(x => x.Counter < 3)],
            HabitListFilter.Strong => [.. habits.Where(x => x.Counter >= 3)],
            _ => [.. habits]
        };
    }

    private List<BoardItem> FilterDailies()
    {
        var today = BoardToday();
        var dailies = EffectiveItems.OfType<DailyItem>();
        _overdueSinceByItemId = DailyRollover.GetOverdueSince(dailies, today, TimeZoneService);
        return _dailyFilter switch
        {
            DailyListFilter.Due => [.. dailies.Where(d => !DailySchedule.IsPostponedAwayFrom(d, today)
                && (DailySchedule.IsDueOnDate(d, today) || _overdueSinceByItemId.ContainsKey(d.Id)))],
            DailyListFilter.NotDue => [.. dailies.Where(d => DailySchedule.IsPostponedAwayFrom(d, today)
                || (!DailySchedule.IsDueOnDate(d, today) && !_overdueSinceByItemId.ContainsKey(d.Id)))],
            _ => [.. dailies]
        };
    }

    private DateOnly? GetDailyOverdueSince(BoardItem item)
    {
        return item is DailyItem
            && _overdueSinceByItemId.TryGetValue(item.Id, out var oldestMiss)
            ? oldestMiss
            : null;
    }

    private List<TodoItem> FilterTodos()
    {
        var todos = EffectiveItems.OfType<TodoItem>();
        return _todoFilter switch
        {
            TodoListFilter.Active => [.. todos.Where(x => !x.IsCompleted)],
            TodoListFilter.Scheduled => [.. todos.Where(x => !x.IsCompleted && x.TodoDueDate is not null)],
            TodoListFilter.Done => [.. todos.Where(x => x.IsCompleted)],
            _ => [.. todos]
        };
    }

    private IReadOnlyList<TodoItem> OrderTodos(IReadOnlyList<TodoItem> items) =>
        _todoFilter switch
        {
            TodoListFilter.Active => TodoOrdering.OrderForActiveTab(items, GetEffectiveSortOrder),
            TodoListFilter.Scheduled => TodoOrdering.OrderForScheduledTab(items),
            _ => [.. items.OrderBy(x => GetEffectiveSortOrder(x) ?? double.MaxValue).ThenBy(x => x.Id)]
        };

    private bool IsItemDraggable() =>
        Section != BoardSection.Todo || _todoFilter == TodoListFilter.Active;

    private enum OptimisticMutationKind
    {
        Override,
        Deletion,
        Creation,
        SortOrder
    }

    private int NextItemMutationVersion(OptimisticMutationKind kind, Guid itemId)
    {
        var key = (kind, itemId);
        var next = _itemMutationVersions.TryGetValue(key, out var current) ? current + 1 : 1;
        _itemMutationVersions[key] = next;
        return next;
    }

    private bool IsCurrentMutationVersion(OptimisticMutationKind kind, Guid itemId, int version) =>
        _itemMutationVersions.TryGetValue((kind, itemId), out var current) && current == version;

    private async Task<bool> TryMutateAsync(Func<Task> work, string failureMessage)
    {
        try
        {
            await work();
            await OnChanged.InvokeAsync();
            return true;
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(failureMessage, Severity.Error);
            return false;
        }
    }

    /// <summary>
    ///     Applies the optimistic UI change, awaits the local-first mutation, and rolls the
    ///     change back if the mutation fails. The rollback does not clobber newer optimistic
    ///     edits on the same item. Send every board mutation through this method so
    ///     optimistic state stays consistent.
    /// </summary>
    private async Task<bool> ApplyMutationAsync(
        OptimisticMutationKind kind,
        Guid itemId,
        Action apply,
        Func<bool> onSuccess,
        Action rollback,
        Func<Task> mutation,
        string failureMessage)
    {
        var version = NextItemMutationVersion(kind, itemId);
        apply();
        InvalidateVisibleCache();
        _needRefresh = true;
        StateHasChanged();

        var ok = await TryMutateAsync(mutation, failureMessage);
        if (!IsCurrentMutationVersion(kind, itemId, version))
        {
            return ok;
        }

        if (ok)
        {
            // When OnChanged re-rendered with the updated snapshot,
            // PruneOptimisticState may have cleared the optimistic entry.
            if (onSuccess())
            {
                InvalidateVisibleCache();
                StateHasChanged();
            }
        }
        else
        {
            rollback();
            InvalidateVisibleCache();
            _needRefresh = true;
            StateHasChanged();
        }

        return ok;
    }

    private Task<bool> ApplyOverrideAsync(Guid itemId, BoardItem optimistic, Func<Task> mutation)
    {
        var hadPrevious = _optimisticOverrides.TryGetValue(itemId, out var previous);
        return ApplyMutationAsync(
            OptimisticMutationKind.Override,
            itemId,
            () => _optimisticOverrides[itemId] = optimistic,
            () => _optimisticOverrides.Remove(itemId),
            () =>
            {
                if (hadPrevious && previous is not null)
                {
                    _optimisticOverrides[itemId] = previous;
                }
                else
                {
                    _optimisticOverrides.Remove(itemId);
                }
            },
            mutation,
            Loc.Board["Couldn't save. Reverted. Try again."]);
    }

    private Task ApplyDeletionAsync(Guid itemId, Func<Task> mutation, string? subject = null) =>
        ApplyMutationAsync(
            OptimisticMutationKind.Deletion,
            itemId,
            () => _optimisticDeletions.Add(itemId),
            () => _optimisticDeletions.Remove(itemId),
            () => _optimisticDeletions.Remove(itemId),
            mutation,
            subject is null
                ? Loc.Board["Couldn't delete. Reverted. Try again."]
                : Loc.Board["Couldn't delete \"{0}\". Reverted. Try again.", subject]);

    private Task ApplyCreationAsync(Guid itemId, BoardItem optimistic, Func<Task> mutation) =>
        ApplyMutationAsync(
            OptimisticMutationKind.Creation,
            itemId,
            () => _optimisticCreations[itemId] = optimistic,
            () => _optimisticCreations.Remove(itemId),
            () => _optimisticCreations.Remove(itemId),
            mutation,
            Loc.Board["Couldn't add. Reverted. Try again."]);

    private Task ApplySortOrderAsync(Guid itemId, double sortOrder, Func<Task> mutation)
    {
        var hadPrevious = _sortOrderOverrides.TryGetValue(itemId, out var previous);
        return ApplyMutationAsync(
            OptimisticMutationKind.SortOrder,
            itemId,
            () => _sortOrderOverrides[itemId] = sortOrder,
            () => _sortOrderOverrides.Remove(itemId),
            () =>
            {
                if (hadPrevious)
                {
                    _sortOrderOverrides[itemId] = previous;
                }
                else
                {
                    _sortOrderOverrides.Remove(itemId);
                }
            },
            mutation,
            Loc.Board["Couldn't reorder. Reverted. Try again."]);
    }
}
