using System.Text.Json;

using App.Shared.RCL.Localization;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     WASM local-first store. Reads come from an in-memory mirror. Writes persist only the rows
///     they touch to IndexedDB, in the background. A mutation commits its row and outbox entry
///     together before it returns, so a closed tab cannot keep the change in memory only.
/// </summary>
#pragma warning disable CA1001 // DI scoped: owns long-lived semaphores released with the app scope.
public sealed class IndexedDbBoardLocalStore : IBoardLocalStore, IBoardLocalStoreExternalChanges, IAsyncDisposable
{
    private const string StoreScript = "_content/App.Shared.RCL/js/boardLocalStore.js";
    private const string WebHelpersScript = "_content/App.Shared.RCL/js/localFirstWeb.js";
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

    private readonly InMemoryBoardLocalStore _inner = new();
    private readonly IJSRuntime _js;
    private readonly ILogger<IndexedDbBoardLocalStore> _logger;
    private readonly BoardSyncStatus? _status;
    private readonly SemaphoreSlim _persistGate = new(1, 1);
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Lock _dirtyGate = new();
    private readonly Lock _scheduleGate = new();
    private readonly HashSet<Guid> _dirtyItemIds = [];
    private readonly HashSet<Guid> _deletedItemIds = [];
    private readonly HashSet<Guid> _dirtyOutboxIds = [];
    private readonly HashSet<Guid> _deletedOutboxIds = [];
    private bool _replaceItems;
    private bool _replaceOutbox;
    private bool _metaDirty;
    private bool _clearAll;
    private bool _loaded;
    private bool _helpersWired;
    private bool _persistenceRequested;
    private bool _disposed;
    private volatile bool _externalReloadPending;
    private TimeSpan _nextRetryDelay = TimeSpan.Zero;
    private CancellationTokenSource? _pendingPersist;
    private DotNetObjectReference<IndexedDbBoardLocalStore>? _selfRef;

    public IndexedDbBoardLocalStore(
        IJSRuntime js,
        ILogger<IndexedDbBoardLocalStore> logger,
        BoardSyncStatus? status = null)
    {
        _js = js;
        _logger = logger;
        _status = status;
    }

    /// <summary>Raised when another tab changed the IndexedDB mirror.</summary>
    public event EventHandler? ExternalChange;

    /// <summary>Raised when the service worker asks the app to drain the outbox.</summary>
    public event EventHandler? BackgroundSyncRequested;

    public async Task EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded)
        {
            return;
        }

        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded)
            {
                return;
            }

            if (!IsBoardStoreLoadedInProcess())
            {
                try
                {
                    await _js.InvokeVoidAsync("habitinatorLoadScript", StoreScript);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Board store loader unavailable. Memory mirror still works.");
                }
            }

            var (loaded, state) = await TryLoadStateAsync(cancellationToken);
            if (loaded && state is not null)
            {
                _inner.ImportState(state);
            }

            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }

        // Cross-tab sync, service worker sync, and persistent storage run off the first-paint path.
        _ = InitializeHelpersInBackgroundAsync();
    }

    private bool IsBoardStoreLoadedInProcess()
    {
        if (_js is not IJSInProcessRuntime sync)
        {
            return false;
        }

        try
        {
            _ = sync.Invoke<bool>("habBoardStore.isOnline");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task InitializeHelpersInBackgroundAsync()
    {
        if (_disposed)
        {
            return;
        }

        await WireBrowserHelpersAsync(CancellationToken.None);
        await RequestPersistentStorageAsync();
    }

    public bool IsOnline()
    {
        try
        {
            if (_js is IJSInProcessRuntime sync)
            {
                return sync.Invoke<bool>("habBoardStore.isOnline");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Online probe failed. The probe assumes online so sync can try.");
        }

        return true;
    }

    public async Task<BoardStoreMeta> GetMetaAsync(CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.GetMetaAsync(cancellationToken);
    }

    public async Task SetMetaAsync(BoardStoreMeta meta, CancellationToken cancellationToken = default)
    {
        await _inner.SetMetaAsync(meta, cancellationToken);
        lock (_dirtyGate)
        {
            _metaDirty = true;
        }

        if (!await PersistNowAsync(cancellationToken))
        {
            ScheduleRetry();
        }
    }

    public async Task<IReadOnlyList<BoardLocalRow>> ListItemsAsync(string userKey, bool includeArchived, CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.ListItemsAsync(userKey, includeArchived, cancellationToken);
    }

    public async Task<BoardLocalRow?> FindItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.FindItemAsync(userKey, id, cancellationToken);
    }

    public Task UpsertItemAsync(BoardLocalRow row, CancellationToken cancellationToken = default)
    {
        var task = _inner.UpsertItemAsync(row, cancellationToken);
        MarkItemUpsert(row.Id);
        SchedulePersist();
        return task;
    }

    public Task UpsertItemsAsync(IReadOnlyList<BoardLocalRow> rows, CancellationToken cancellationToken = default)
    {
        var task = _inner.UpsertItemsAsync(rows, cancellationToken);
        lock (_dirtyGate)
        {
            if (!_replaceItems)
            {
                foreach (var id in rows.Select(row => row.Id))
                {
                    _deletedItemIds.Remove(id);
                    _dirtyItemIds.Add(id);
                }
            }
        }

        SchedulePersist();
        return task;
    }

    public Task DeleteItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default)
    {
        var task = _inner.DeleteItemAsync(userKey, id, cancellationToken);
        MarkItemDelete(id);
        SchedulePersist();
        return task;
    }

    public Task DeleteAllItemsAsync(string userKey, CancellationToken cancellationToken = default)
    {
        var task = _inner.DeleteAllItemsAsync(userKey, cancellationToken);
        MarkItemsReplaced();
        SchedulePersist();
        return task;
    }

    /// <summary>
    ///     A server snapshot replaces the mirror. Persist before the caller advances the sync
    ///     cursor, so a crash cannot leave the cursor ahead of the rows it points at.
    /// </summary>
    public async Task ReplaceAllItemsAsync(string userKey, IReadOnlyList<BoardLocalRow> rows, string? cursor, CancellationToken cancellationToken = default)
    {
        await _inner.ReplaceAllItemsAsync(userKey, rows, cursor, cancellationToken);
        lock (_dirtyGate)
        {
            _replaceItems = true;
            _dirtyItemIds.Clear();
            _deletedItemIds.Clear();
            _metaDirty = true;
        }

        if (await PersistNowAsync(cancellationToken))
        {
            await BroadcastAsync(cancellationToken);
        }
        else
        {
            ScheduleRetry();
        }
    }

    /// <summary>
    ///     Applies a delta in one pass instead of a lookup per item, then persists once.
    /// </summary>
    public async Task ApplyDeltaAsync(
        string userKey,
        IReadOnlyList<BoardItem> upserts,
        IReadOnlyList<Guid> deletedIds,
        CancellationToken cancellationToken = default)
    {
        if (upserts.Count == 0 && deletedIds.Count == 0)
        {
            return;
        }

        var existing = await _inner.ListItemsAsync(userKey, includeArchived: true, cancellationToken);
        var awaitingCreate = existing.ToDictionary(row => row.Id, row => row.AwaitingServerCreate);

        foreach (var id in deletedIds)
        {
            await _inner.DeleteItemAsync(userKey, id, cancellationToken);
        }

        foreach (var item in upserts)
        {
            awaitingCreate.TryGetValue(item.Id, out var awaiting);
            await _inner.UpsertItemAsync(BoardLocalRow.FromModel(userKey, item, awaiting), cancellationToken);
        }

        lock (_dirtyGate)
        {
            if (!_replaceItems)
            {
                foreach (var id in deletedIds)
                {
                    _dirtyItemIds.Remove(id);
                    _deletedItemIds.Add(id);
                }

                foreach (var id in upserts.Select(item => item.Id))
                {
                    _deletedItemIds.Remove(id);
                    _dirtyItemIds.Add(id);
                }
            }
        }

        if (await PersistNowAsync(cancellationToken))
        {
            await BroadcastAsync(cancellationToken);
        }
        else
        {
            ScheduleRetry();
        }
    }

    public async Task<IReadOnlyList<BoardOutboxEntry>> ListOutboxAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.ListOutboxAsync(userKey, cancellationToken);
    }

    public async Task<BoardOutboxEntry?> FindOutboxAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.FindOutboxAsync(operationId, cancellationToken);
    }

    public Task EnqueueOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default)
    {
        var task = _inner.EnqueueOutboxAsync(entry, cancellationToken);
        MarkOutboxUpsert(entry.OperationId);
        ScheduleImmediatePersist();
        return task;
    }

    public Task UpdateOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default)
    {
        var task = _inner.UpdateOutboxAsync(entry, cancellationToken);
        MarkOutboxUpsert(entry.OperationId);
        ScheduleImmediatePersist();
        return task;
    }

    public Task UpdateOutboxBatchAsync(IReadOnlyList<BoardOutboxEntry> entries, CancellationToken cancellationToken = default)
    {
        var task = _inner.UpdateOutboxBatchAsync(entries, cancellationToken);
        lock (_dirtyGate)
        {
            if (!_replaceOutbox)
            {
                foreach (var id in entries.Select(entry => entry.OperationId))
                {
                    _deletedOutboxIds.Remove(id);
                    _dirtyOutboxIds.Add(id);
                }
            }
        }

        ScheduleImmediatePersist();
        return task;
    }

    public Task DeleteOutboxAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        var task = _inner.DeleteOutboxAsync(operationId, cancellationToken);
        MarkOutboxDelete(operationId);
        ScheduleImmediatePersist();
        return task;
    }

    public Task ClearOutboxForUserAsync(string userKey, CancellationToken cancellationToken = default)
    {
        var task = _inner.ClearOutboxForUserAsync(userKey, cancellationToken);
        lock (_dirtyGate)
        {
            _replaceOutbox = true;
            _dirtyOutboxIds.Clear();
            _deletedOutboxIds.Clear();
        }

        ScheduleImmediatePersist();
        return task;
    }

    public async Task<bool> HasOutboxAsync(string userKey, CancellationToken cancellationToken = default)
    {
        await ReloadIfAnotherTabChangedAsync(cancellationToken);
        return await _inner.HasOutboxAsync(userKey, cancellationToken);
    }

    /// <summary>
    ///     Applies the row change and its outbox entry to the in-memory mirror, then waits for
    ///     one IndexedDB transaction that commits both. Without this override the default store
    ///     path would debounce the row and fire-and-forget the outbox, so a killed tab could
    ///     show a change that was never saved.
    /// </summary>
    public async Task ApplyItemMutationAsync(
        BoardLocalRow row,
        bool deleteItem,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (deleteItem)
        {
            await _inner.DeleteItemAsync(row.UserKey, row.Id, cancellationToken);
        }
        else
        {
            await _inner.UpsertItemAsync(row, cancellationToken);
        }

        await _inner.EnqueueOutboxAsync(entry, cancellationToken);

        lock (_dirtyGate)
        {
            if (!_replaceItems)
            {
                if (deleteItem)
                {
                    _dirtyItemIds.Remove(row.Id);
                    _deletedItemIds.Add(row.Id);
                }
                else
                {
                    _deletedItemIds.Remove(row.Id);
                    _dirtyItemIds.Add(row.Id);
                }
            }

            if (!_replaceOutbox)
            {
                _deletedOutboxIds.Remove(entry.OperationId);
                _dirtyOutboxIds.Add(entry.OperationId);
            }
        }

        if (await PersistNowAsync(cancellationToken))
        {
            _ = AfterDurableWriteAsync(CancellationToken.None);
        }
        else
        {
            ScheduleRetry();
        }
    }

    /// <summary>
    ///     Applies a batch of row changes and the outbox entry in one IndexedDB transaction.
    ///     Sort-order rebalances use this so a closed tab cannot keep rows the server never saw.
    /// </summary>
    public async Task ApplyItemMutationBatchAsync(
        IReadOnlyList<BoardLocalRow> rows,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        await _inner.UpsertItemsAsync(rows, cancellationToken);
        await _inner.EnqueueOutboxAsync(entry, cancellationToken);

        lock (_dirtyGate)
        {
            if (!_replaceItems)
            {
                foreach (var id in rows.Select(row => row.Id))
                {
                    _deletedItemIds.Remove(id);
                    _dirtyItemIds.Add(id);
                }
            }

            if (!_replaceOutbox)
            {
                _deletedOutboxIds.Remove(entry.OperationId);
                _dirtyOutboxIds.Add(entry.OperationId);
            }
        }

        if (await PersistNowAsync(cancellationToken))
        {
            _ = AfterDurableWriteAsync(CancellationToken.None);
        }
        else
        {
            ScheduleRetry();
        }
    }

    public async Task ApplyBulkItemMutationsAsync(
        IReadOnlyList<BoardLocalRow> upsertRows,
        IReadOnlyList<Guid> deleteItemIds,
        string userKey,
        IReadOnlyList<BoardOutboxEntry> entries,
        IReadOnlyList<Guid>? supersededOutboxIds = null,
        CancellationToken cancellationToken = default)
    {
        await _inner.ApplyBulkItemMutationsAsync(
            upsertRows, deleteItemIds, userKey, entries, supersededOutboxIds, cancellationToken);

        lock (_dirtyGate)
        {
            if (!_replaceItems)
            {
                foreach (var id in upsertRows.Select(row => row.Id))
                {
                    _deletedItemIds.Remove(id);
                    _dirtyItemIds.Add(id);
                }

                foreach (var id in deleteItemIds)
                {
                    _dirtyItemIds.Remove(id);
                    _deletedItemIds.Add(id);
                }
            }

            if (!_replaceOutbox)
            {
                foreach (var id in entries.Select(entry => entry.OperationId))
                {
                    _deletedOutboxIds.Remove(id);
                    _dirtyOutboxIds.Add(id);
                }

                if (supersededOutboxIds is not null)
                {
                    foreach (var id in supersededOutboxIds)
                    {
                        _dirtyOutboxIds.Remove(id);
                        _deletedOutboxIds.Add(id);
                    }
                }
            }
        }

        if (await PersistNowAsync(cancellationToken))
        {
            _ = AfterDurableWriteAsync(CancellationToken.None);
        }
        else
        {
            ScheduleRetry();
        }
    }

    public async Task ClearAllStateAsync(CancellationToken cancellationToken = default)
    {
        await _inner.ClearAllStateAsync(cancellationToken);
        lock (_dirtyGate)
        {
            _clearAll = true;
            _replaceItems = false;
            _replaceOutbox = false;
            _metaDirty = false;
            _dirtyItemIds.Clear();
            _deletedItemIds.Clear();
            _dirtyOutboxIds.Clear();
            _deletedOutboxIds.Clear();
        }

        if (await PersistNowAsync(cancellationToken))
        {
            await BroadcastAsync(cancellationToken);
        }
        else
        {
            ScheduleRetry();
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingPersist();
        if (!await PersistNowAsync(cancellationToken))
        {
            ScheduleRetry();
        }
    }

    /// <summary>
    ///     Runs on the JS thread when another tab saved the mirror. Marks the in-memory copy
    ///     stale and lets the next read reload it. Reloading here would race a local mutation.
    /// </summary>
    [JSInvokable]
    public Task OnExternalBoardChanged()
    {
        _externalReloadPending = true;
        try
        {
            ExternalChange?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "An external board change subscriber failed.");
        }

        return Task.CompletedTask;
    }

    /// <summary>Runs when the service worker's background sync wakes a visible client.</summary>
    [JSInvokable]
    public Task OnBackgroundSync()
    {
        try
        {
            BackgroundSyncRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A background sync subscriber failed.");
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingPersist();
        try
        {
            await _js.InvokeVoidAsync("habitinatorCrossTab.stop", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopping the cross-tab listener failed.");
        }

        try
        {
            await _js.InvokeVoidAsync("habitinatorServiceWorkerSync.stop", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stopping the service worker listener failed.");
        }

        _selfRef?.Dispose();
        _selfRef = null;
        await _persistGate.WaitAsync(CancellationToken.None);
        try
        {
            _persistGate.Dispose();
        }
        finally
        {
            // Dispose releases the gate lock. Nothing more to release.
        }
        _loadGate.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<(bool Loaded, BoardLocalState? State)> TryLoadStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var parts = await _js.InvokeAsync<BoardLocalLoadParts?>("habBoardStore.loadParts", cancellationToken);
            if (parts is not null)
            {
                return (true, ReadParts(parts));
            }
        }
        catch (Exception ex)
        {
            // A cached page can pair a new runtime with the previous JS file. Fall back to
            // the single-document load instead of losing the mirror.
            _logger.LogDebug(ex, "Part load unavailable. Falling back to the full local state.");
        }

        try
        {
            var raw = await _js.InvokeAsync<string?>("habBoardStore.load", cancellationToken);
            if (string.IsNullOrEmpty(raw))
            {
                return (true, null);
            }

            try
            {
                var state = SharedJson.Deserialize<BoardLocalState>(raw);
                return (true, state);
            }
            catch (JsonException jsonEx)
            {
                _logger.LogWarning(jsonEx, "Local board cache is corrupt. Clearing it so next sync rebuilds the mirror.");
                try
                {
                    await _js.InvokeVoidAsync("habBoardStore.clear", cancellationToken);
                }
                catch (Exception clearEx)
                {
                    _logger.LogDebug(clearEx, "Clearing corrupt board cache failed.");
                }

                return (true, null);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "IndexedDB board load skipped. Memory mirror still works.");
            return (false, null);
        }
    }

    private BoardLocalState ReadParts(BoardLocalLoadParts parts)
    {
        var items = ReadRows<BoardLocalRow>(
            parts.Items,
            ex => _logger.LogWarning(ex, "Skipping a corrupt local board row."));
        var outbox = ReadRows<BoardOutboxEntry>(
            parts.Outbox,
            ex => _logger.LogWarning(ex, "Skipping a corrupt local outbox entry."));
        var meta = ReadMeta(parts.Meta);
        return new BoardLocalState(items, outbox, meta);
    }

    private static List<T> ReadRows<T>(List<string> rawValues, Action<JsonException> logCorrupt)
        where T : class
    {
        var rows = new List<T>(rawValues.Count);
        foreach (var raw in rawValues)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            try
            {
                if (SharedJson.Deserialize<T>(raw) is { } row)
                {
                    rows.Add(row);
                }
            }
            catch (JsonException ex)
            {
                // One damaged row must not discard the rest of the mirror.
                logCorrupt(ex);
            }
        }

        return rows;
    }

    private BoardStoreMeta ReadMeta(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new BoardStoreMeta();
        }

        try
        {
            return SharedJson.Deserialize<BoardStoreMeta>(raw) ?? new BoardStoreMeta();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Skipping a corrupt local board meta row.");
            return new BoardStoreMeta();
        }
    }

    /// <summary>
    ///     Wires the browser helpers once. Failures are non-fatal. The local mirror still works,
    ///     but it misses cross-tab and background wake-ups.
    /// </summary>
    private async Task WireBrowserHelpersAsync(CancellationToken cancellationToken)
    {
        if (_helpersWired)
        {
            return;
        }

        _helpersWired = true;
        try
        {
            await _js.InvokeVoidAsync("habitinatorLoadScript", WebHelpersScript);
            _selfRef = DotNetObjectReference.Create(this);
            await _js.InvokeVoidAsync("habitinatorCrossTab.start", cancellationToken, _selfRef);
            await _js.InvokeVoidAsync("habitinatorServiceWorkerSync.start", cancellationToken, _selfRef);
            await _js.InvokeVoidAsync("habitinatorBackgroundSync.registerPeriodic", cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Browser local-first helpers are unavailable.");
        }
    }

    private async Task ReloadIfAnotherTabChangedAsync(CancellationToken cancellationToken)
    {
        if (!_externalReloadPending || _disposed)
        {
            return;
        }

        // The flag is only consumed after a successful save and read. A failed write
        // keeps it set so the next read retries instead of dropping local changes.
        if (!await PersistNowAsync(cancellationToken))
        {
            ScheduleRetry();
            return;
        }

        var (loaded, state) = await TryLoadStateAsync(cancellationToken);
        if (!loaded)
        {
            return;
        }

        _inner.ImportState(state ?? new BoardLocalState());
        _externalReloadPending = false;
    }

    private async Task AfterDurableWriteAsync(CancellationToken cancellationToken)
    {
        await RequestPersistentStorageAsync();
        await BroadcastAsync(cancellationToken);

        try
        {
            await _js.InvokeVoidAsync("habitinatorBackgroundSync.register", cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Registering background sync failed.");
        }
    }

    private async Task RequestPersistentStorageAsync()
    {
        if (_persistenceRequested)
        {
            return;
        }

        _persistenceRequested = true;
        try
        {
            await _js.InvokeVoidAsync("habitinatorStorage.requestPersist", CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The browser refused the persistent storage request.");
        }
    }

    private async Task BroadcastAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _js.InvokeVoidAsync("habitinatorCrossTab.broadcast", cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Broadcasting a local board change failed.");
        }
    }

    private void MarkItemUpsert(Guid id)
    {
        lock (_dirtyGate)
        {
            if (_replaceItems)
            {
                return;
            }

            _deletedItemIds.Remove(id);
            _dirtyItemIds.Add(id);
        }
    }

    private void MarkItemDelete(Guid id)
    {
        lock (_dirtyGate)
        {
            if (_replaceItems)
            {
                return;
            }

            _dirtyItemIds.Remove(id);
            _deletedItemIds.Add(id);
        }
    }

    private void MarkItemsReplaced()
    {
        lock (_dirtyGate)
        {
            _replaceItems = true;
            _dirtyItemIds.Clear();
            _deletedItemIds.Clear();
        }
    }

    private void MarkOutboxUpsert(Guid operationId)
    {
        lock (_dirtyGate)
        {
            if (_replaceOutbox)
            {
                return;
            }

            _deletedOutboxIds.Remove(operationId);
            _dirtyOutboxIds.Add(operationId);
        }
    }

    private void MarkOutboxDelete(Guid operationId)
    {
        lock (_dirtyGate)
        {
            if (_replaceOutbox)
            {
                return;
            }

            _dirtyOutboxIds.Remove(operationId);
            _deletedOutboxIds.Add(operationId);
        }
    }

    private void SchedulePersist()
    {
        if (_disposed)
        {
            return;
        }

        CancellationToken token;
        lock (_scheduleGate)
        {
            if (_disposed)
            {
                return;
            }

            CancelPendingPersistLocked();
            var cts = new CancellationTokenSource();
            _pendingPersist = cts;
            token = cts.Token;
        }

        _ = PersistAfterDelayAsync(DebounceDelay, token);
    }

    private void ScheduleImmediatePersist()
    {
        if (_disposed)
        {
            return;
        }

        lock (_scheduleGate)
        {
            if (_disposed)
            {
                return;
            }

            CancelPendingPersistLocked();
        }

        _ = PersistOrRetryAsync();
    }

    private void ScheduleRetry()
    {
        if (_disposed)
        {
            return;
        }

        TimeSpan delay;
        CancellationToken token;
        lock (_scheduleGate)
        {
            if (_disposed)
            {
                return;
            }

            _nextRetryDelay = _nextRetryDelay <= TimeSpan.Zero
                ? RetryDelay
                : TimeSpan.FromTicks(Math.Min(MaxRetryDelay.Ticks, _nextRetryDelay.Ticks * 2));
            delay = _nextRetryDelay;
            CancelPendingPersistLocked();
            var cts = new CancellationTokenSource();
            _pendingPersist = cts;
            token = cts.Token;
        }

        _ = PersistAfterDelayAsync(delay, token);
    }

    private async Task PersistOrRetryAsync()
    {
        if (await PersistNowAsync(CancellationToken.None))
        {
            return;
        }

        ScheduleRetry();
    }

    private void CancelPendingPersist()
    {
        lock (_scheduleGate)
        {
            CancelPendingPersistLocked();
        }
    }

    private void CancelPendingPersistLocked()
    {
        var pending = _pendingPersist;
        _pendingPersist = null;
        if (pending is null)
        {
            return;
        }

        try
        {
            pending.Cancel();
            pending.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "The scheduler ignores cancel races on rapid writes.");
        }
    }

    private async Task PersistAfterDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
            if (await PersistNowAsync(CancellationToken.None))
            {
                return;
            }

            ScheduleRetry();
        }
        catch (OperationCanceledException)
        {
            // A newer write superseded this persist.
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "IndexedDB board persist failed.");
            ScheduleRetry();
        }
    }

    private async Task<bool> PersistNowAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return true;
        }

        await _persistGate.WaitAsync(cancellationToken);
        PendingPersist? pending = null;
        try
        {
            if (_disposed)
            {
                return true;
            }

            pending = TakePending();
            if (pending.IsEmpty)
            {
                _nextRetryDelay = TimeSpan.Zero;
                return true;
            }

            var items = CollectItems(pending);
            var outbox = CollectOutbox(pending);
            var itemIds = items.Select(r => r.Id.ToString("D")).ToArray();
            var itemJsons = items.Select(SharedJson.Serialize).ToArray();
            var outboxIds = outbox.Select(e => e.OperationId.ToString("D")).ToArray();
            var outboxJsons = outbox.Select(SharedJson.Serialize).ToArray();
            var deletedItemIds = pending.DeletedItemIds.Select(id => id.ToString("D")).ToArray();
            var deletedOutboxIds = pending.DeletedOutboxIds.Select(id => id.ToString("D")).ToArray();
            var metaJson = pending.MetaDirty ? SharedJson.Serialize(await _inner.GetMetaAsync(cancellationToken)) : null;

            await _js.InvokeVoidAsync(
                "habBoardStore.saveParts",
                cancellationToken,
                pending.ClearAll,
                pending.ReplaceItems,
                deletedItemIds,
                itemIds,
                itemJsons,
                pending.ReplaceOutbox,
                deletedOutboxIds,
                outboxIds,
                outboxJsons,
                metaJson);
            _nextRetryDelay = TimeSpan.Zero;
            _status?.SetLocalStoreProblem(null);
            return true;
        }
        catch (Exception ex)
        {
            if (pending is not null)
            {
                RestorePending(pending);
            }

            _logger.LogTrace(ex, "IndexedDB board persist failed.");
            _status?.SetLocalStoreProblem(Loc.System["Changes are not being saved on this device. Free space or export a backup."]);
            return false;
        }
        finally
        {
            _persistGate.Release();
        }
    }

    private void RestorePending(PendingPersist pending)
    {
        lock (_dirtyGate)
        {
            if (pending.ClearAll)
            {
                // A clear supersedes every row change in the same payload.
                _clearAll = true;
                return;
            }

            if (pending.ReplaceItems)
            {
                _replaceItems = true;
            }
            else if (!_replaceItems)
            {
                foreach (var id in pending.DeletedItemIds.Where(id => !_dirtyItemIds.Contains(id)))
                {
                    _deletedItemIds.Add(id);
                }

                foreach (var id in pending.DirtyItemIds.Where(id => !_deletedItemIds.Contains(id)))
                {
                    _dirtyItemIds.Add(id);
                }
            }

            if (pending.ReplaceOutbox)
            {
                _replaceOutbox = true;
            }
            else if (!_replaceOutbox)
            {
                foreach (var id in pending.DeletedOutboxIds.Where(id => !_dirtyOutboxIds.Contains(id)))
                {
                    _deletedOutboxIds.Add(id);
                }

                foreach (var id in pending.DirtyOutboxIds.Where(id => !_deletedOutboxIds.Contains(id)))
                {
                    _dirtyOutboxIds.Add(id);
                }
            }

            if (pending.MetaDirty)
            {
                _metaDirty = true;
            }
        }
    }

    private PendingPersist TakePending()
    {
        lock (_dirtyGate)
        {
            var pending = new PendingPersist(
                _clearAll,
                _replaceItems,
                [.. _dirtyItemIds],
                [.. _deletedItemIds],
                _replaceOutbox,
                [.. _dirtyOutboxIds],
                [.. _deletedOutboxIds],
                _metaDirty);

            _clearAll = false;
            _replaceItems = false;
            _replaceOutbox = false;
            _metaDirty = false;
            _dirtyItemIds.Clear();
            _deletedItemIds.Clear();
            _dirtyOutboxIds.Clear();
            _deletedOutboxIds.Clear();
            return pending;
        }
    }

    private List<BoardLocalRow> CollectItems(PendingPersist pending)
    {
        if (pending.ReplaceItems)
        {
            return _inner.ExportItems();
        }

        var rows = new List<BoardLocalRow>(pending.DirtyItemIds.Length);
        foreach (var id in pending.DirtyItemIds)
        {
            if (_inner.ExportItem(id) is { } row)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private List<BoardOutboxEntry> CollectOutbox(PendingPersist pending)
    {
        if (pending.ReplaceOutbox)
        {
            return _inner.ExportOutbox();
        }

        var rows = new List<BoardOutboxEntry>(pending.DirtyOutboxIds.Length);
        foreach (var id in pending.DirtyOutboxIds)
        {
            if (_inner.ExportOutbox(id) is { } row)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private sealed record PendingPersist(
        bool ClearAll,
        bool ReplaceItems,
        Guid[] DirtyItemIds,
        Guid[] DeletedItemIds,
        bool ReplaceOutbox,
        Guid[] DirtyOutboxIds,
        Guid[] DeletedOutboxIds,
        bool MetaDirty)
    {
        public bool IsEmpty =>
            !ClearAll
            && !ReplaceItems
            && !ReplaceOutbox
            && !MetaDirty
            && DirtyItemIds.Length == 0
            && DeletedItemIds.Length == 0
            && DirtyOutboxIds.Length == 0
            && DeletedOutboxIds.Length == 0;
    }
}
#pragma warning restore CA1001
