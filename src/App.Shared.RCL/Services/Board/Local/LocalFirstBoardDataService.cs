using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>Shared local-first board. Reads and writes go to <see cref="IBoardLocalStore" /> with no network on the hot path. <see cref="BoardSyncCoordinator" /> moves queued writes and pulls remote changes.</summary>
#pragma warning disable CA1001 // DI singleton: owns a long-lived SemaphoreSlim and is never disposed by the container.
public sealed partial class LocalFirstBoardDataService(
    IBoardLocalStore store,
    ICurrentUserKeyProvider users,
    RemoteBoardDataService remote,
    IServiceProvider services,
    IUserDayService userDay,
    BoardSyncStatus syncStatus,
    ILogger<LocalFirstBoardDataService> logger)
    : IBoardDataService, IBoardLocalStoreLifecycle
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How long the streak refresh waits for the server before it falls back to local counters.</summary>
    private static readonly TimeSpan RemoteStreakTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Operations currently on the wire. Guarded by <see cref="_gate" />. Used to keep delete coalescing away from creates that may already have reached the server.</summary>
    private readonly HashSet<Guid> _inFlightOutboxOperations = [];

    /// <summary>Last snapshot read from the local store. Serves the synchronous fast path in the board component. Cleared on every mutation and user switch.</summary>
    private volatile CachedBoardSnapshot? _cachedSnapshot;

    /// <summary>
    ///     Snapshot plus the local day and user it was built for. Daily completion is
    ///     day-relative, and a quiet re-login can switch accounts, so neither an old day
    ///     nor another user's rows may drive the board.
    /// </summary>
    private sealed record CachedBoardSnapshot(BoardSnapshot Snapshot, DateOnly Today, string UserKey);

    /// <summary>Raised whenever a local board mutation is applied to the store.</summary>
    public event EventHandler? Mutated;

    private async Task<DateOnly> TodayAsync(CancellationToken cancellationToken)
    {
        await userDay.InitializeAsync(cancellationToken);
        return userDay.Today;
    }

    public Task EnsureStoreReadyAsync(CancellationToken cancellationToken = default) =>
        store.EnsureReadyAsync(cancellationToken);

    public async Task ClearAllLocalStateAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _cachedSnapshot = null;
            await store.ClearAllStateAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        await store.FlushAsync(cancellationToken);
    }

    public bool TryGetCachedSnapshot(out BoardSnapshot? snapshot)
    {
        var cached = _cachedSnapshot;
        if (cached is null || cached.Today != userDay.Today)
        {
            snapshot = null;
            return false;
        }

        snapshot = cached.Snapshot;
        return true;
    }

    public async Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        // Local-first: never touch the network here. The board renders the
        // SQLite mirror immediately and BoardSyncCoordinator pulls remote
        // changes in the background after InitialBoardLoad completes.
        // Prefs read stays outside the gate so sync work never blocks it.
        var today = await TodayAsync(cancellationToken);

        // The board repaint after a mutation, palette search, the schedule,
        // and the stats fallback all read here. A snapshot for the same local
        // day and user stays valid until a mutation, sync, or user switch
        // replaces it, so serve it before paying for a full row read and mapping.
        // Resolving the user key is a memory read in the app; the row read it
        // avoids is not.
        var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
        if (userKey is not null && IsWarm(_cachedSnapshot, userKey, today))
        {
            return _cachedSnapshot!.Snapshot;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            userKey ??= (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
            if (string.IsNullOrWhiteSpace(userKey))
            {
                return EmptySnapshot();
            }

            if (IsWarm(_cachedSnapshot, userKey, today))
            {
                return _cachedSnapshot!.Snapshot;
            }

            var snap = ReadSnapshot(await store.ListItemsAsync(userKey, includeArchived: false, cancellationToken), today);
            _cachedSnapshot = new CachedBoardSnapshot(snap, today, userKey);
            return snap;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsWarm(CachedBoardSnapshot? cached, string userKey, DateOnly today) =>
        cached is not null
        && cached.Today == today
        && string.Equals(cached.UserKey, userKey, StringComparison.Ordinal);

    // Only GetItemAsync uses this now (deep links into a fresh mirror).
    // GetSnapshotAsync stays local-only so first paint never waits on network.
    private async Task<BoardSnapshot?> TryFetchAndReplaceIfEmptyAsync(string userKey, CancellationToken cancellationToken)
    {
        if (syncStatus.IsPaused)
        {
            return null;
        }

        BoardSnapshot? fresh = null;
        try
        {
            fresh = await remote.GetSnapshotAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Initial board hydrate from API skipped. Offline or error.");
        }

        if (fresh is null)
        {
            return null;
        }

        var today = await TodayAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureUserScopeAsync(userKey, cancellationToken);
            var current = ReadSnapshot(await store.ListItemsAsync(userKey, includeArchived: false, cancellationToken), today);
            if (!IsEmpty(current))
            {
                _cachedSnapshot = new CachedBoardSnapshot(current, today, userKey);
                return current;
            }

            await ReplaceMirrorAsync(userKey, fresh, cancellationToken);
            var replaced = ReadSnapshot(await store.ListItemsAsync(userKey, includeArchived: false, cancellationToken), today);
            _cachedSnapshot = new CachedBoardSnapshot(replaced, today, userKey);
            return replaced;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        var row = await FindScopedRowAsync(itemId, cancellationToken);
        if (row is null)
        {
            // Fresh scopes start with an empty mirror. Pull once under the same rule as GetSnapshotAsync.
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is not null)
            {
                await TryFetchAndReplaceIfEmptyAsync(userKey, cancellationToken);
                row = await FindScopedRowAsync(itemId, cancellationToken);
            }
        }

        if (row is null || row.IsArchived)
        {
            return null;
        }

        if (row.Section is BoardSection.Habit or BoardSection.Daily)
        {
            var today = await TodayAsync(cancellationToken);
            return ToEffectiveModel(row, today);
        }

        return row.ToModel();
    }

    private async Task<BoardLocalRow?> FindScopedRowAsync(Guid itemId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            userKey ??= (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
            if (string.IsNullOrWhiteSpace(userKey))
            {
                return null;
            }

            return await store.FindItemAsync(userKey, itemId, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);
        var userKey = await users.GetUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey))
        {
            try
            {
                userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
            }
            catch
            {
                userKey = null;
            }

            if (string.IsNullOrWhiteSpace(userKey))
            {
                return [];
            }
        }

        // The server owns streak math. A missed day resets the streak
        // without touching any board row. The local mirror then keeps
        // the old Counter until a full snapshot replaces it. Use the
        // remote map when online so the board keeps the correct
        // prerendered snapshot instead of flipping back to stale values.
        // Remote fetch runs alongside the local list so slow networks cost
        // max(remote, local) instead of the sum. Callers invoke this off the
        // critical path (post-paint refresh and warmup).
        // Data saver is on. Skip the fetch while paused. The board opens from local data only.
        var remoteTask = syncStatus.IsPaused ? null : TryGetRemoteStreakMapAsync(cancellationToken);
        var pendingTask = CollectPendingStreakIdsAsync(userKey, cancellationToken);

        IReadOnlyList<BoardLocalRow> items;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            items = await store.ListItemsAsync(userKey, includeArchived: false, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        var remoteMap = remoteTask is null ? null : await remoteTask;
        if (remoteMap is null)
        {
            return BuildLocalStreakMap(items);
        }

        var pendingIds = await pendingTask;
        var (merged, changedRows) = ComputeMergedStreakMap(items, remoteMap, pendingIds);
        if (changedRows.Count > 0)
        {
            // Counter corrections hit SQLite off the return path. The merged
            // values are already in hand, so N per-row writes never delay UI.
            _ = PersistStreakCorrectionsAsync(changedRows);
        }

        return merged;
    }

    private async Task<Dictionary<Guid, int>?> TryGetRemoteStreakMapAsync(CancellationToken cancellationToken)
    {
        // The HTTP client default timeout is far longer than a board repaint
        // should wait. Fall back to local counters so a slow or cold server does
        // not block the streak display.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RemoteStreakTimeout);
        try
        {
            return await remote.GetStreakMapAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Remote streak map timed out. Falling back to local counters.");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Remote streak map unavailable. Use local counters.");
            return null;
        }
    }

    private static Dictionary<Guid, int> BuildLocalStreakMap(IReadOnlyList<BoardLocalRow> items) =>
        items
            .Where(x => x.Section == BoardSection.Daily)
            .ToDictionary(x => x.Id, x => x.Counter);

    private async Task<HashSet<Guid>> CollectPendingStreakIdsAsync(string userKey, CancellationToken cancellationToken)
    {
        try
        {
            var pending = await store.ListOutboxAsync(userKey, cancellationToken);
            return BoardOutboxReferencedIds.CollectFromPayloads(
                pending.Select(p => (p.Kind, p.PayloadJson)));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not list outbox for streak merge.");
            return [];
        }
    }

    private static (Dictionary<Guid, int> Merged, List<BoardLocalRow> Changed) ComputeMergedStreakMap(
        IReadOnlyList<BoardLocalRow> items,
        Dictionary<Guid, int> remoteMap,
        HashSet<Guid> pendingIds)
    {
        // Pending outbox ops mean the server has not seen our latest optimistic
        // streak yet. Keep the local Counter for those items so a retro check-in
        // does not flicker back to the pre-sync value.
        var merged = new Dictionary<Guid, int>(remoteMap.Count);
        List<BoardLocalRow> changed = [];
        foreach (var row in items.Where(x => x.Section == BoardSection.Daily))
        {
            if (pendingIds.Contains(row.Id))
            {
                merged[row.Id] = row.Counter;
                continue;
            }

            if (remoteMap.TryGetValue(row.Id, out var streak))
            {
                merged[row.Id] = streak;
                if (row.Counter != streak)
                {
                    row.Counter = streak;
                    changed.Add(row);
                }
            }
            else
            {
                merged[row.Id] = row.Counter;
            }
        }

        foreach (var kvp in remoteMap.Where(kvp => !merged.ContainsKey(kvp.Key)))
        {
            merged[kvp.Key] = kvp.Value;
        }

        return (merged, changed);
    }

    private async Task PersistStreakCorrectionsAsync(List<BoardLocalRow> changedRows)
    {
        if (changedRows.Count == 0)
        {
            return;
        }
        try
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                await store.UpsertItemsAsync(changedRows, CancellationToken.None);
                _cachedSnapshot = null;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Background streak correction skipped.");
        }
    }

    private async Task EnsureUserScopeAsync(string userKey, CancellationToken cancellationToken)
    {
        var meta = await store.GetMetaAsync(cancellationToken);
        if (meta.BoundUserKey is null)
        {
            await store.SetMetaAsync(new BoardStoreMeta { BoundUserKey = userKey, LastSyncCursorUtc = meta.LastSyncCursorUtc }, cancellationToken);
            return;
        }

        if (string.Equals(meta.BoundUserKey, userKey, StringComparison.Ordinal))
        {
            return;
        }

        _cachedSnapshot = null;
        _lastOutboxPruneUtc = DateTime.MinValue;
        await store.DeleteAllItemsAsync(meta.BoundUserKey, cancellationToken);
        await store.ClearOutboxForUserAsync(meta.BoundUserKey, cancellationToken);
        await store.SetMetaAsync(new BoardStoreMeta { BoundUserKey = userKey }, cancellationToken);
    }

    private async Task<string?> ResolveAuthedUserKeyAsync(CancellationToken cancellationToken)
    {
        // GetUserKeyAsync already returns null without a token, so one provider call is enough.
        // A separate HasAuthAsync check costs a second encrypted read on the first-paint path.
        var userKey = await users.GetUserKeyAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(userKey) ? null : userKey;
    }

    private static BoardSnapshot ReadSnapshot(IReadOnlyList<BoardLocalRow> items, DateOnly today)
    {
        var (habits, dailies, todos) = OrderRows(items, today);
        return new(habits, dailies, todos);
    }

    private static (List<HabitItem> Habits, List<DailyItem> Dailies, List<TodoItem> Todos) OrderRows(
        IReadOnlyList<BoardLocalRow> items, DateOnly today)
    {
        List<HabitItem> habits = [.. BoardOrdering.SortHabits(
            items.Where(x => x.Section == BoardSection.Habit),
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)
            .Select(x => ToEffectiveModel(x, today))
            .OfType<HabitItem>()];
        List<DailyItem> dailies = [.. BoardOrdering.SortDailies(
            items.Where(x => x.Section == BoardSection.Daily),
            x => IsDailyRowCompleteForToday(x, today),
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)
            .Select(x => ToEffectiveModel(x, today))
            .OfType<DailyItem>()];
        List<TodoItem> todos = [.. BoardOrdering.SortTodos(
            items.Where(x => x.Section == BoardSection.Todo)
                .Select(x => ToEffectiveModel(x, today))
                .OfType<TodoItem>(),
            x => x.IsCompleted,
            x => x.TodoDueDate,
            x => x.SortOrder ?? double.MaxValue,
            x => x.CreatedAtUtc ?? DateTimeOffset.MaxValue,
            x => x.Id)];
        return (habits, dailies, todos);
    }

    internal static BoardItem ToEffectiveModel(BoardLocalRow row, DateOnly today) =>
        BoardItemMapper.WithLocalDay(row.ToModel(), today);

    internal static void EnsureLocalHabitPeriodCurrent(BoardLocalRow row, DateOnly today)
    {
        if (row.Section != BoardSection.Habit)
        {
            return;
        }

        var current = HabitResetSchedule.PeriodStartFor(today, row.ResetPeriod);
        if (row.HabitPeriodStart is null)
        {
            row.HabitPeriodStart = current;
            return;
        }

        if (HabitResetSchedule.NeedsReset(row.HabitPeriodStart, today, row.ResetPeriod))
        {
            row.Counter = 0;
            row.NegativeCounter = 0;
            row.HabitPeriodStart = current;
        }
    }

    private static bool IsDailyRowCompleteForToday(BoardLocalRow row, DateOnly today) =>
        DailySchedule.IsCompletedForToday(row.DailyLastCompletedOn, row.IsCompleted, today);

    private static bool IsEmpty(BoardSnapshot s) =>
        s.Habits.Count == 0 && s.Dailies.Count == 0 && s.Todos.Count == 0;

    private static BoardSnapshot EmptySnapshot() => new([], [], []);
}
#pragma warning restore CA1001
