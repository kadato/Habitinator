using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    /// <summary>How long a full snapshot mirror stays fresh. Older mirrors fall back to a full
    /// pull instead of a delta, so rows deleted without tombstones cannot linger as ghosts.</summary>
    private static readonly TimeSpan FullMirrorMaxAge = TimeSpan.FromHours(24);

    public async Task<bool> TryPullRemoteMirrorAsync(CancellationToken cancellationToken = default) =>
        (await TryPullRemoteMirrorDetailedAsync(cancellationToken)).Success;

    internal async Task<(bool Success, bool Changed)> TryPullRemoteMirrorDetailedAsync(CancellationToken cancellationToken = default)
    {
        var userKey = await users.GetUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey) || !await users.HasAuthAsync(cancellationToken))
        {
            return (false, false);
        }

        await store.EnsureReadyAsync(cancellationToken);

        string? cursor;
        bool fullMirrorStale;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureUserScopeAsync(userKey, cancellationToken);
            var meta = await store.GetMetaAsync(cancellationToken);
            cursor = meta.LastSyncCursorUtc;
            fullMirrorStale = meta.LastFullMirrorUtc is not { } stamped
                || DateTimeOffset.UtcNow - stamped >= FullMirrorMaxAge;
        }
        finally
        {
            _gate.Release();
        }

        // A stale full mirror is a reason to also pull a snapshot, not a reason to
        // skip the delta. Skipping the delta here used to stall every remote change
        // whenever one outbox row stayed behind, because the snapshot path refused
        // to replace the mirror while the outbox was non-empty.
        var pulledDelta = false;
        var deltaChanged = false;
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            (var hasResult, var success, var changed) = await TryPullDeltaMirrorAsync(userKey, cursor, cancellationToken);
            if (hasResult)
            {
                pulledDelta = success;
                deltaChanged = changed;
                if (!fullMirrorStale || !success)
                {
                    return (success, changed);
                }
            }
        }

        var pulledSnapshot = await TryPullSnapshotMirrorAsync(userKey, cancellationToken);
        return (pulledSnapshot || pulledDelta, pulledSnapshot || deltaChanged);
    }

    private async Task<(bool HasResult, bool Success, bool Changed)> TryPullDeltaMirrorAsync(string userKey, string cursor, CancellationToken cancellationToken)
    {
        // Pull paged deltas and merge them before applying so a large backlog
        // never arrives as one huge payload. Pages share one apply so skip-id
        // filtering and the stored cursor stay consistent.
        var items = new List<BoardSyncItem>();
        var deleted = new List<Guid>();
        var finalCursor = cursor;
        string? pageCursor = cursor;

        for (var page = 0; page < RemoteBoardDataService.SyncMaxPages; page++)
        {
            BoardSyncDelta? pageDelta;
            try
            {
                pageDelta = await remote.TryGetSyncDeltaAsync(pageCursor, RemoteBoardDataService.SyncPageSize, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Sync delta pull failed; falling back to a full snapshot.");
                return (false, false, false);
            }

            if (pageDelta is null || pageDelta.Items is null || pageDelta.DeletedItemIds is null)
            {
                if (page == 0)
                {
                    // A malformed delta must not advance the cursor. Clear it so the
                    // next pull asks for a full snapshot instead.
                    await ResetSyncCursorAsync(cancellationToken);
                    return (false, false, false);
                }

                break;
            }

            items.AddRange(pageDelta.Items);
            deleted.AddRange(pageDelta.DeletedItemIds);
            finalCursor = pageDelta.NextCursor;
            if (pageDelta.Items.Count + pageDelta.DeletedItemIds.Count < RemoteBoardDataService.SyncPageSize)
            {
                break;
            }

            pageCursor = pageDelta.NextCursor;
        }

        if (items.Count == 0 && deleted.Count == 0)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var meta = await store.GetMetaAsync(cancellationToken);
                if (!string.Equals(meta.LastSyncCursorUtc, finalCursor, StringComparison.Ordinal))
                {
                    meta.LastSyncCursorUtc = finalCursor;
                    await store.SetMetaAsync(meta, cancellationToken);
                }
                return (true, true, false);
            }
            finally
            {
                _gate.Release();
            }
        }

        var delta = new BoardSyncDelta(items, deleted, finalCursor);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var pending = await store.ListOutboxAsync(userKey, cancellationToken);
            var skipIds = BoardOutboxReferencedIds.CollectFromPayloads(
                pending.Select(p => (p.Kind, p.PayloadJson)));

            await ApplySyncDeltaAsync(userKey, delta, skipIds, cancellationToken);

            var meta = await store.GetMetaAsync(cancellationToken);
            meta.LastSyncCursorUtc = delta.NextCursor;
            await store.SetMetaAsync(meta, cancellationToken);
            _cache.Invalidate();
            return (true, true, true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ResetSyncCursorAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var meta = await store.GetMetaAsync(cancellationToken);
            meta.LastSyncCursorUtc = null;
            await store.SetMetaAsync(meta, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryPullSnapshotMirrorAsync(string userKey, CancellationToken cancellationToken)
    {
        BoardSnapshot snap;
        try
        {
            snap = await remote.GetSnapshotAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Sync snapshot pull failed (offline or error).");
            return false;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (snap.Truncated)
            {
                // The server capped the snapshot. Replacing the mirror now would drop
                // rows that did not fit. Reset the delta cursor so the next sync pages
                // through every row instead, and mark the mirror fresh so the snapshot
                // path is not retried on the next tick.
                logger.LogWarning("Board snapshot was truncated. Keeping the local mirror and switching to the sync delta.");
                var truncatedMeta = await store.GetMetaAsync(cancellationToken);
                truncatedMeta.LastSyncCursorUtc = DateTimeOffset.MinValue.ToString("O");
                truncatedMeta.LastFullMirrorUtc = DateTimeOffset.UtcNow;
                await store.SetMetaAsync(truncatedMeta, cancellationToken);
                return false;
            }

            await ReplaceMirrorAsync(userKey, snap, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReplaceMirrorAsync(string userKey, BoardSnapshot snap, CancellationToken cancellationToken)
    {
        List<BoardLocalRow> rows = [
            .. snap.Habits.Select(h => BoardLocalRow.FromModel(userKey, h, false)),
            .. snap.Dailies.Select(d => BoardLocalRow.FromModel(userKey, d, false)),
            .. snap.Todos.Select(t => BoardLocalRow.FromModel(userKey, t, false))];
        await PreservePendingRowsAsync(userKey, rows, cancellationToken);
        await store.ReplaceAllItemsAsync(userKey, rows, ComputeMirrorCursor(snap), cancellationToken);
        var meta = await store.GetMetaAsync(cancellationToken);
        meta.LastFullMirrorUtc = DateTimeOffset.UtcNow;
        await store.SetMetaAsync(meta, cancellationToken);
        _cache.Invalidate();
    }

    /// <summary>
    ///     Keeps the local rows for items with pending outbox operations when a server
    ///     snapshot replaces the mirror. The pending operations were built on those rows,
    ///     and their server changes are filtered out of delta pulls for the same reason.
    ///     Without this, a full refresh would overwrite optimistic edits that never reached
    ///     the server.
    /// </summary>
    private async Task PreservePendingRowsAsync(
        string userKey,
        List<BoardLocalRow> rows,
        CancellationToken cancellationToken)
    {
        var pending = await store.ListOutboxAsync(userKey, cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var pendingIds = BoardOutboxReferencedIds.CollectFromPayloads(
            pending.Select(entry => (entry.Kind, entry.PayloadJson)));
        if (pendingIds.Count == 0)
        {
            return;
        }

        var existing = await store.ListItemsAsync(userKey, includeArchived: true, cancellationToken);
        var preserved = existing.Where(row => pendingIds.Contains(row.Id)).ToList();
        if (preserved.Count == 0)
        {
            return;
        }

        rows.RemoveAll(row => pendingIds.Contains(row.Id));
        rows.AddRange(preserved);
    }

    private static string ComputeMirrorCursor(BoardSnapshot snap)
    {
        DateTimeOffset? m = null;
        foreach (var x in snap.Habits.Cast<BoardItem>().Concat(snap.Dailies).Concat(snap.Todos))
        {
            if (x.ServerUpdatedAtUtc is { } u)
            {
                m = m is null || u > m ? u : m;
            }
        }

        // An empty snapshot must not advance the delta cursor from the client
        // clock. A client that runs ahead of the server would skip the first
        // rows the server writes. MinValue makes the next delta a full catch-up.
        return (m ?? DateTimeOffset.MinValue).ToString("O");
    }

    private async Task ApplySyncDeltaAsync(
        string userKey,
        BoardSyncDelta delta,
        HashSet<Guid> skipIds,
        CancellationToken cancellationToken)
    {
        var deletedIds = delta.DeletedItemIds
            .Where(id => !skipIds.Contains(id))
            .ToList();
        var upserts = delta.Items
            .Where(entry => !skipIds.Contains(entry.Item.Id))
            .Select(entry => entry.Item)
            .ToList();

        await store.ApplyDeltaAsync(userKey, upserts, deletedIds, cancellationToken);
    }
}
