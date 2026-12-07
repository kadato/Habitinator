using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    /// <summary>Ordered pending operations for the sync details UI. Empty when signed out.</summary>
    public async Task<IReadOnlyList<BoardOutboxEntry>> GetPendingOutboxAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                var meta = await store.GetMetaAsync(cancellationToken);
                if (string.IsNullOrEmpty(meta.BoundUserKey))
                {
                    return [];
                }

                userKey = meta.BoundUserKey;
            }

            return (await store.ListOutboxAsync(userKey, cancellationToken))
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.OperationId)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     Clears the retry counter and backoff for one queued operation so the sync
    ///     details UI can retry immediately instead of waiting out the next backoff window.
    /// </summary>
    public async Task<bool> RetryOutboxOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var existing = await store.FindOutboxAsync(operationId, cancellationToken);
            if (existing is null)
            {
                return false;
            }

            ResetRetryState(existing);
            await store.UpdateOutboxAsync(existing, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Clears the retry counter and backoff for every queued operation of the current user.</summary>
    public async Task<int> RetryAllOutboxOperationsAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return 0;
            }

            var pending = await store.ListOutboxAsync(userKey, cancellationToken);
            if (pending.Count == 0)
            {
                return 0;
            }

            foreach (var entry in pending)
            {
                ResetRetryState(entry);
            }

            await store.UpdateOutboxBatchAsync(pending, cancellationToken);
            return pending.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ResetRetryState(BoardOutboxEntry entry)
    {
        entry.AttemptCount = 0;
        entry.LastAttemptUtc = null;
        entry.LastError = null;
        entry.LastFailureWasTransient = false;
    }

    /// <summary>Drops one queued operation so the sync details UI can clear a failed operation without wiping the queue.</summary>
    public async Task<bool> DiscardOutboxOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        var rowChanged = false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var existing = await store.FindOutboxAsync(operationId, cancellationToken);
            if (existing is null)
            {
                return false;
            }

            if (_inFlightOutboxOperations.Contains(operationId))
            {
                logger.LogInformation("Refusing to discard operation {OperationId} while it is in flight.", operationId);
                return false;
            }

            var pending = await store.ListOutboxAsync(existing.UserKey, cancellationToken);
            var itemId = BoardOutboxReferencedIds.ExtractItemId(existing.Kind, existing.PayloadJson);
            var itemOperations = itemId is null
                ? pending.Where(o => o.OperationId == operationId).ToList()
                : pending
                    .Where(o => BoardOutboxReferencedIds.ReferencesItem(o.Kind, o.PayloadJson, itemId.Value))
                    .ToList();
            if (!itemOperations.Any(o => o.OperationId == operationId))
            {
                // A malformed payload must still be discardable.
                itemOperations.Add(existing);
            }

            // A later operation for the same item may be on the wire. Restoring the
            // row under it would make the response patch a row the user just discarded.
            if (itemOperations.Any(o => _inFlightOutboxOperations.Contains(o.OperationId)))
            {
                logger.LogInformation("Refusing to discard operation {OperationId}: an operation for the same item is in flight.", operationId);
                return false;
            }

            if (itemId is not null)
            {
                rowChanged = await RestoreDiscardedRowAsync(existing.UserKey, itemId.Value, itemOperations, cancellationToken);
            }

            // The delta cursor advanced past server changes that were skipped while
            // these operations were pending. Force a full pull so the row converges
            // even when the discard leaves no queued operation behind for it.
            var meta = await store.GetMetaAsync(cancellationToken);
            if (string.Equals(meta.BoundUserKey, existing.UserKey, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(meta.LastSyncCursorUtc))
            {
                meta.LastSyncCursorUtc = null;
                await store.SetMetaAsync(meta, cancellationToken);
            }

            foreach (var entry in itemOperations)
            {
                await store.DeleteOutboxAsync(entry.OperationId, cancellationToken);
            }

            _cachedSnapshot = null;
        }
        finally
        {
            _gate.Release();
        }

        if (rowChanged)
        {
            try
            {
                Mutated?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                logger.LogTrace(ex, "A mutation subscriber failed after a discard.");
            }

            await NotifyBoardRefreshAsync();
        }

        RequestSyncSoon();
        return true;
    }

    /// <summary>
    ///     Puts the local row back to the state before the discarded operations. A pending
    ///     create means the server never had the row, so it is removed. Otherwise the oldest
    ///     base snapshot is the state the row had when the chain of edits began.
    /// </summary>
    /// <returns>True when the local row changed and the board should reload.</returns>
    private async Task<bool> RestoreDiscardedRowAsync(
        string userKey,
        Guid itemId,
        IReadOnlyList<BoardOutboxEntry> operations,
        CancellationToken cancellationToken)
    {
        if (operations.Any(o => o.Kind == BoardOutboxOperationKind.Create))
        {
            var existing = await store.FindItemAsync(userKey, itemId, cancellationToken);
            if (existing is null)
            {
                return false;
            }

            await store.DeleteItemAsync(userKey, itemId, cancellationToken);
            return true;
        }

        var baseJson = operations
            .OrderBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.OperationId)
            .Select(o => o.BaseItemJson)
            .FirstOrDefault(json => !string.IsNullOrWhiteSpace(json));
        if (string.IsNullOrWhiteSpace(baseJson))
        {
            // Entries queued by an older build have no base. Leaving the row alone
            // is safer than deleting it. The forced full pull replaces it next.
            return false;
        }

        BoardLocalRow? baseRow;
        try
        {
            baseRow = SharedJson.Deserialize<BoardLocalRow>(baseJson);
        }
        catch (System.Text.Json.JsonException ex)
        {
            logger.LogWarning(ex, "Could not restore the base row for item {ItemId}. The next pull replaces it.", itemId);
            return false;
        }

        if (baseRow is null)
        {
            return false;
        }

        baseRow.UserKey = userKey;
        baseRow.AwaitingServerCreate = false;
        await store.UpsertItemAsync(baseRow, cancellationToken);
        return true;
    }

    private async Task NotifyBoardRefreshAsync()
    {
        try
        {
            if (services.GetService<RemoteBoardRefreshService>() is { } refresh)
            {
                await refresh.NotifyFromRemoteAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogTrace(ex, "Refreshing the board after a discard failed.");
        }
    }

    public async Task<string?> TryGetStuckOutboxHintAsync(int minAttempts, CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return null;
            }

            var row = (await store.ListOutboxAsync(userKey, cancellationToken))
                .Where(o => o.AttemptCount >= minAttempts && !o.LastFailureWasTransient)
                .OrderByDescending(o => o.AttemptCount)
                .FirstOrDefault();

            if (row is null)
            {
                return null;
            }

            return Loc.System["Couldn't sync."];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Queued writes the server has not acknowledged yet. Zero when signed out.</summary>
    public async Task<int> GetPendingOutboxCountAsync(CancellationToken cancellationToken = default)
    {
        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return 0;
            }

            return (await store.ListOutboxAsync(userKey, cancellationToken)).Count;
        }
        finally
        {
            _gate.Release();
        }
    }
}
