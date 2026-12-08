using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

public interface IBoardLocalStore
{
    Task EnsureReadyAsync(CancellationToken cancellationToken = default);

    Task<BoardStoreMeta> GetMetaAsync(CancellationToken cancellationToken = default);

    Task SetMetaAsync(BoardStoreMeta meta, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BoardLocalRow>> ListItemsAsync(string userKey, bool includeArchived, CancellationToken cancellationToken = default);

    Task<BoardLocalRow?> FindItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default);

    Task UpsertItemAsync(BoardLocalRow row, CancellationToken cancellationToken = default);

    /// <summary>Upserts many rows. A store that can batch should override this to commit them together.</summary>
    async Task UpsertItemsAsync(IReadOnlyList<BoardLocalRow> rows, CancellationToken cancellationToken = default)
    {
        foreach (var row in rows)
        {
            await UpsertItemAsync(row, cancellationToken);
        }
    }

    Task DeleteItemAsync(string userKey, Guid id, CancellationToken cancellationToken = default);

    Task DeleteAllItemsAsync(string userKey, CancellationToken cancellationToken = default);

    Task ReplaceAllItemsAsync(string userKey, IReadOnlyList<BoardLocalRow> rows, string? cursor, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Applies a sync delta to the mirror: delete the listed ids, then upsert the listed items,
    ///     preserving <see cref="BoardLocalRow.AwaitingServerCreate" /> on rows that already exist.
    ///     Stores that can batch should override this. The default loops the single-item methods.
    /// </summary>
    async Task ApplyDeltaAsync(
        string userKey,
        IReadOnlyList<BoardItem> upserts,
        IReadOnlyList<Guid> deletedIds,
        CancellationToken cancellationToken = default)
    {
        foreach (var id in deletedIds)
        {
            await DeleteItemAsync(userKey, id, cancellationToken);
        }

        foreach (var item in upserts)
        {
            var existing = await FindItemAsync(userKey, item.Id, cancellationToken);
            var awaiting = existing?.AwaitingServerCreate ?? false;
            await UpsertItemAsync(BoardLocalRow.FromModel(userKey, item, awaiting), cancellationToken);
        }
    }

    Task<IReadOnlyList<BoardOutboxEntry>> ListOutboxAsync(string userKey, CancellationToken cancellationToken = default);

    Task<BoardOutboxEntry?> FindOutboxAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task EnqueueOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Applies a local item change and enqueues its outbox operation. A store that
    ///     persists overrides this to commit both writes in one transaction, so a
    ///     crash cannot leave a changed row without the operation that syncs it.
    /// </summary>
    async Task ApplyItemMutationAsync(
        BoardLocalRow row,
        bool deleteItem,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (deleteItem)
        {
            await DeleteItemAsync(row.UserKey, row.Id, cancellationToken);
        }
        else
        {
            await UpsertItemAsync(row, cancellationToken);
        }

        await EnqueueOutboxAsync(entry, cancellationToken);
    }

    /// <summary>
    ///     Applies several row changes and one outbox operation together. A store that
    ///     persists overrides this to commit the batch in one transaction.
    /// </summary>
    async Task ApplyItemMutationBatchAsync(
        IReadOnlyList<BoardLocalRow> rows,
        BoardOutboxEntry entry,
        CancellationToken cancellationToken = default)
    {
        await UpsertItemsAsync(rows, cancellationToken);
        await EnqueueOutboxAsync(entry, cancellationToken);
    }

    /// <summary>
    ///     Applies a bulk mutation across many rows and outbox entries in one transaction.
    /// </summary>
    async Task ApplyBulkItemMutationsAsync(
        IReadOnlyList<BoardLocalRow> upsertRows,
        IReadOnlyList<Guid> deleteItemIds,
        string userKey,
        IReadOnlyList<BoardOutboxEntry> entries,
        IReadOnlyList<Guid>? supersededOutboxIds = null,
        CancellationToken cancellationToken = default)
    {
        if (upsertRows.Count > 0)
        {
            await UpsertItemsAsync(upsertRows, cancellationToken);
        }

        foreach (var id in deleteItemIds)
        {
            await DeleteItemAsync(userKey, id, cancellationToken);
        }

        if (entries.Count > 0)
        {
            await UpdateOutboxBatchAsync(entries, cancellationToken);
        }

        if (supersededOutboxIds is { Count: > 0 })
        {
            await DeleteOutboxBatchAsync(supersededOutboxIds, cancellationToken);
        }
    }

    Task UpdateOutboxAsync(BoardOutboxEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Updates many outbox rows. A store that can batch overrides this to commit them together.</summary>
    async Task UpdateOutboxBatchAsync(IReadOnlyList<BoardOutboxEntry> entries, CancellationToken cancellationToken = default)
    {
        foreach (var entry in entries)
        {
            await UpdateOutboxAsync(entry, cancellationToken);
        }
    }

    Task DeleteOutboxAsync(Guid operationId, CancellationToken cancellationToken = default);

    /// <summary>Deletes many outbox rows. A store that can batch should override this to commit them together.</summary>
    async Task DeleteOutboxBatchAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken = default)
    {
        foreach (var operationId in operationIds)
        {
            await DeleteOutboxAsync(operationId, cancellationToken);
        }
    }

    Task ClearOutboxForUserAsync(string userKey, CancellationToken cancellationToken = default);

    Task<bool> HasOutboxAsync(string userKey, CancellationToken cancellationToken = default);

    /// <summary>Wipes every cached row, outbox entry, and cursor. Logout and account deletion call it.</summary>
    Task ClearAllStateAsync(CancellationToken cancellationToken = default);

    /// <summary>Persists buffered changes. Stores that write through do nothing.</summary>
    Task FlushAsync(CancellationToken cancellationToken = default);
}
