using System.Text.Json;

using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Microsoft.JSInterop;

namespace App.Web.Client.Services;

/// <summary>
///     WASM local-first store. Reads come from an in-memory mirror. Writes persist only the rows
///     they touch to IndexedDB, in the background.
/// </summary>
#pragma warning disable CA1001 // DI scoped: owns long-lived semaphores released with the app scope.
public sealed class IndexedDbBoardLocalStore : IBoardLocalStore
{
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = SharedJsonSerializerContext.Default
    };

    private readonly InMemoryBoardLocalStore _inner = new();
    private readonly IJSRuntime _js;
    private readonly ILogger<IndexedDbBoardLocalStore> _logger;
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
    private CancellationTokenSource? _pendingPersist;

    public IndexedDbBoardLocalStore(IJSRuntime js, ILogger<IndexedDbBoardLocalStore> logger)
    {
        _js = js;
        _logger = logger;
    }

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

            try
            {
                await _js.InvokeVoidAsync("habitinatorLoadScript", "_content/App.Shared.RCL/js/boardLocalStore.js");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Board store loader unavailable. Memory mirror still works.");
            }

            try
            {
                var raw = await _js.InvokeAsync<string?>("habBoardStore.load", cancellationToken);
                if (!string.IsNullOrEmpty(raw))
                {
                    try
                    {
                        var state = JsonSerializer.Deserialize<BoardLocalState>(raw, Serializer);
                        if (state is not null)
                        {
                            _inner.ImportState(state);
                        }
                    }
                    catch (System.Text.Json.JsonException jsonEx)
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
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "IndexedDB board load skipped. Memory mirror still works.");
            }

            _loaded = true;
        }
        finally
        {
            _loadGate.Release();
        }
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

    public Task<BoardStoreMeta> GetMetaAsync(CancellationToken cancellationToken = default) =>
        _inner.GetMetaAsync(cancellationToken);

    public Task SetMetaAsync(BoardStoreMeta meta, CancellationToken cancellationToken = default)
    {
        var task = _inner.SetMetaAsync(meta, cancellationToken);
        lock (_dirtyGate)
        {
            _metaDirty = true;
        }

        SchedulePersist();
        return task;
    }

    public Task<IReadOnlyList<BoardLocalRow>> ListItemsAsync(string userKey, bool includeArchived, CancellationToken cancellationToken = default) =>
        _inner.ListItemsAsync(userKey, includeArchived, cancellationToken);

    public Task<BoardLocalRow?> FindItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default) =>
        _inner.FindItemAsync(userKey, id, cancellationToken);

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

    public Task ReplaceAllItemsAsync(string userKey, IReadOnlyList<BoardLocalRow> rows, string? cursor, CancellationToken cancellationToken = default)
    {
        var task = _inner.ReplaceAllItemsAsync(userKey, rows, cursor, cancellationToken);
        lock (_dirtyGate)
        {
            _replaceItems = true;
            _dirtyItemIds.Clear();
            _deletedItemIds.Clear();
            _metaDirty = true;
        }

        SchedulePersist();
        return task;
    }

    public Task<IReadOnlyList<BoardOutboxEntry>> ListOutboxAsync(string userKey, CancellationToken cancellationToken = default) =>
        _inner.ListOutboxAsync(userKey, cancellationToken);

    public Task<BoardOutboxEntry?> FindOutboxAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        _inner.FindOutboxAsync(operationId, cancellationToken);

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

    public Task<bool> HasOutboxAsync(string userKey, CancellationToken cancellationToken = default) =>
        _inner.HasOutboxAsync(userKey, cancellationToken);

    public Task ClearAllStateAsync(CancellationToken cancellationToken = default)
    {
        var task = _inner.ClearAllStateAsync(cancellationToken);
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

        SchedulePersist();
        return task;
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        CancelPendingPersist();
        await PersistNowAsync(cancellationToken);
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
        CancellationTokenSource cts;
        lock (_scheduleGate)
        {
            CancelPendingPersistLocked();
            cts = new CancellationTokenSource();
            _pendingPersist = cts;
        }

        _ = PersistAfterDelayAsync(TimeSpan.FromMilliseconds(250), cts.Token);
    }

    private void ScheduleImmediatePersist()
    {
        lock (_scheduleGate)
        {
            CancelPendingPersistLocked();
        }

        _ = PersistNowAsync(CancellationToken.None);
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
            await PersistNowAsync(CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // A newer write superseded this persist.
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "IndexedDB board persist failed.");
        }
    }

    private async Task PersistNowAsync(CancellationToken cancellationToken)
    {
        await _persistGate.WaitAsync(cancellationToken);
        PendingPersist? pending = null;
        try
        {
            pending = TakePending();
            if (pending.IsEmpty)
            {
                return;
            }

            var payload = new BoardLocalPersist(
                pending.ClearAll,
                pending.ReplaceItems,
                CollectItems(pending),
                [.. pending.DeletedItemIds],
                pending.ReplaceOutbox,
                CollectOutbox(pending),
                [.. pending.DeletedOutboxIds],
                pending.MetaDirty ? await _inner.GetMetaAsync(cancellationToken) : null);

            var raw = await Task.Run(() => JsonSerializer.Serialize(payload, Serializer), cancellationToken);
            await _js.InvokeVoidAsync("habBoardStore.save", cancellationToken, raw);
        }
        catch (Exception ex)
        {
            if (pending is not null)
            {
                RestorePending(pending);
            }

            _logger.LogTrace(ex, "IndexedDB board persist failed.");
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
