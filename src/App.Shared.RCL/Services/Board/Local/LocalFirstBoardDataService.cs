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

    /// <summary>Guards the one-time subscription to the local store's cross-tab events.</summary>
    private int _storeEventsWired;

    /// <summary>Guards the one-time restore of the persisted last-synced time.</summary>
    private int _lastSyncedHydrated;

    /// <summary>How long a background streak refresh waits for the server.</summary>
    private static readonly TimeSpan RemoteStreakBackgroundTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Minimum gap between background streak refreshes started by board reads.</summary>
    private static readonly TimeSpan StreakRefreshInterval = TimeSpan.FromSeconds(5);

    /// <summary>Guards against piling up background streak refreshes. 1 while one is running.</summary>
    private int _streakRefreshRunning;

    /// <summary>Last background streak refresh start, in UTC ticks.</summary>
    private long _lastStreakRefreshTicks;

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

    public Task EnsureStoreReadyAsync(CancellationToken cancellationToken = default)
    {
        WireStoreEvents();
        return EnsureStoreReadyCoreAsync(cancellationToken);
    }

    private async Task EnsureStoreReadyCoreAsync(CancellationToken cancellationToken)
    {
        await store.EnsureReadyAsync(cancellationToken);
        if (Interlocked.Exchange(ref _lastSyncedHydrated, 1) == 1)
        {
            return;
        }

        try
        {
            var meta = await store.GetMetaAsync(cancellationToken);
            if (meta.LastSyncedUtc is { } lastSynced)
            {
                syncStatus.SetLastSynced(lastSynced);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not restore the last-synced time.");
        }
    }

    /// <summary>Persists the last-synced time so the indicator survives a reload.</summary>
    public async Task SetLastSyncedUtcAsync(DateTimeOffset value, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var meta = await store.GetMetaAsync(cancellationToken);
            meta.LastSyncedUtc = value;
            await store.SetMetaAsync(meta, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     Subscribes to the optional store events exactly once. The web store raises them
    ///     when another tab writes the mirror or the service worker wakes a hidden client.
    /// </summary>
    private void WireStoreEvents()
    {
        if (store is not IBoardLocalStoreExternalChanges external
            || Interlocked.Exchange(ref _storeEventsWired, 1) == 1)
        {
            return;
        }

        external.ExternalChange += OnExternalStoreChange;
        external.BackgroundSyncRequested += OnBackgroundSyncRequested;
    }

    private void OnExternalStoreChange(object? sender, EventArgs e)
    {
        // Another tab changed IndexedDB. Drop the warm snapshot so the next read reloads
        // the mirror, then ask the board to repaint through the existing refresh path.
        _cachedSnapshot = null;
        _ = NotifyExternalStoreChangeAsync();
    }

    private async Task NotifyExternalStoreChangeAsync()
    {
        try
        {
            var refresh = services.GetService<RemoteBoardRefreshService>();
            if (refresh is not null)
            {
                await refresh.NotifyFromRemoteAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Refreshing the board after another tab's change failed.");
        }
    }

    private void OnBackgroundSyncRequested(object? sender, EventArgs e)
    {
        try
        {
            services.GetService<IBoardSyncRequestor>()?.RequestBackgroundSync();
        }
        catch (Exception ex)
        {
            logger.LogTrace(ex, "Could not request a background board sync.");
        }
    }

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
        WireStoreEvents();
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
        WireStoreEvents();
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

        // The local mirror is the read path. The server owns the missed-day reset,
        // so its map corrects these counters in the background. A board render must
        // not wait on a round trip for numbers it already has.
        var local = BuildLocalStreakMap(items);

        if (!syncStatus.IsPaused && !syncStatus.IsOffline)
        {
            RequestStreakRefresh(userKey);
        }

        return local;
    }

    /// <summary>Starts one background streak refresh when the last one is old enough. Reads never wait on it.</summary>
    private void RequestStreakRefresh(string userKey)
    {
        var now = DateTime.UtcNow.Ticks;
        if (now - Volatile.Read(ref _lastStreakRefreshTicks) < StreakRefreshInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _streakRefreshRunning, 1, 0) != 0)
        {
            return;
        }

        Volatile.Write(ref _lastStreakRefreshTicks, now);
        _ = Task.Run(() => RefreshStreaksInBackgroundAsync(userKey));
    }

    private async Task RefreshStreaksInBackgroundAsync(string userKey)
    {
        try
        {
            using var timeout = new CancellationTokenSource(RemoteStreakBackgroundTimeout);
            var remoteMap = await remote.GetStreakMapAsync(timeout.Token);

            // The account can change while the request is on the wire. Applying one
            // user's streaks to another user's rows would be worse than a stale map.
            var currentUserKey = await ResolveAuthedUserKeyAsync(CancellationToken.None);
            if (!string.Equals(currentUserKey, userKey, StringComparison.Ordinal))
            {
                return;
            }

            IReadOnlyList<BoardLocalRow> items;
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                items = await store.ListItemsAsync(userKey, includeArchived: false, CancellationToken.None);
            }
            finally
            {
                _gate.Release();
            }

            var pendingIds = await CollectPendingStreakIdsAsync(userKey, CancellationToken.None);
            var (_, changedRows) = ComputeMergedStreakMap(items, remoteMap, pendingIds);
            if (await PersistStreakCorrectionsAsync(changedRows))
            {
                await NotifyStreaksRefreshedAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Timeout or shutdown.
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Background streak refresh failed.");
        }
        finally
        {
            Interlocked.Exchange(ref _streakRefreshRunning, 0);
        }
    }

    private async Task NotifyStreaksRefreshedAsync()
    {
        try
        {
            var refresh = services.GetService<RemoteBoardRefreshService>();
            if (refresh is not null)
            {
                await refresh.NotifyFromRemoteAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Notifying the board after a streak refresh failed.");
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

    private async Task<bool> PersistStreakCorrectionsAsync(List<BoardLocalRow> changedRows)
    {
        if (changedRows.Count == 0)
        {
            return false;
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

            return true;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Background streak correction skipped.");
            return false;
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

        // Keep the previous user's rows and outbox. Both stores already key them by
        // user, and an acknowledged local write must survive a device handed to
        // another account. Reset the cursor so this user starts with a full pull
        // instead of continuing from the other account's position.
        _cachedSnapshot = null;
        syncStatus.SetLastSynced(null);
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
