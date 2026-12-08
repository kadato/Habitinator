using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    private async Task CommitCreateSuccessAsync(
        Guid operationId, Guid clientId, BoardItem serverItem, string userKey, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var pending = await store.ListOutboxAsync(userKey, cancellationToken);
            List<BoardOutboxEntry> remappedRows = [];
            var hasNewerPendingOps = false;
            foreach (var row in pending)
            {
                var remapped = BoardOutboxPayloadMapper.RemapClientToServerId(row.Kind, row.PayloadJson, clientId, serverItem.Id);
                if (!string.Equals(remapped, row.PayloadJson, StringComparison.Ordinal))
                {
                    row.PayloadJson = remapped;
                    remappedRows.Add(row);
                    if (row.OperationId != operationId)
                    {
                        hasNewerPendingOps = true;
                    }
                }
                else if (row.OperationId != operationId
                    && !_inFlightOutboxOperations.Contains(row.OperationId)
                    && (BoardOutboxReferencedIds.ReferencesItem(row.Kind, row.PayloadJson, clientId)
                        || BoardOutboxReferencedIds.ReferencesItem(row.Kind, row.PayloadJson, serverItem.Id)))
                {
                    hasNewerPendingOps = true;
                }
            }

            var localRow = await store.FindItemAsync(userKey, clientId, cancellationToken);
            if (localRow is null)
            {
                // The item was deleted while this create was in flight. The delete is queued, and
                // its payload is remapped below, so keep the item deleted locally.
                logger.LogInformation(
                    "Create operation {OperationId} was acknowledged after its local item was removed. Keeping it deleted.",
                    operationId);
            }
            else if (hasNewerPendingOps)
            {
                // Preserve newer local optimistic edits queued behind this create. Adopt only
                // the authoritative server id and version so the UI never flickers backwards.
                await store.DeleteItemAsync(userKey, clientId, cancellationToken);
                localRow.Id = serverItem.Id;
                localRow.AwaitingServerCreate = false;
                localRow.ServerUpdatedAtUtc = serverItem.ServerUpdatedAtUtc ?? localRow.ServerUpdatedAtUtc;
                await store.UpsertItemAsync(localRow, cancellationToken);
                _cache.RemoveItem(clientId);
                _cache.UpdateAfterMutation(localRow.ToModel());
            }
            else
            {
                await store.DeleteItemAsync(userKey, clientId, cancellationToken);
                await store.UpsertItemAsync(BoardLocalRow.FromModel(userKey, serverItem, false), cancellationToken);
                _cache.RemoveItem(clientId);
                _cache.UpdateAfterMutation(serverItem);
            }

            if (remappedRows.Count > 0)
            {
                await store.UpdateOutboxBatchAsync(remappedRows, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PatchLocalAsync(Guid itemId, string userKey, BoardItem? serverItem, CancellationToken cancellationToken)
    {
        if (serverItem is null)
        {
            // The server no longer has this row. Another client hard deleted the row, or a demo reseed wiped it.
            // Drop the ghost locally and pull a full mirror so the mirror rows converge too.
            await DropGhostAndRefreshMirrorAsync(itemId, userKey, cancellationToken);
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var row = await store.FindItemAsync(userKey, itemId, cancellationToken);
            if (row is null)
            {
                return;
            }

            var pending = await store.ListOutboxAsync(userKey, cancellationToken);
            var hasNewerPendingOps = pending.Any(o =>
                !_inFlightOutboxOperations.Contains(o.OperationId)
                && BoardOutboxReferencedIds.ReferencesItem(o.Kind, o.PayloadJson, itemId));

            if (hasNewerPendingOps)
            {
                // Newer local mutations are still queued for this item. Keep the optimistic
                // local fields intact and only advance the server version for conflict rebasing.
                if (serverItem.ServerUpdatedAtUtc is { } nextVersion)
                {
                    row.ServerUpdatedAtUtc = nextVersion;
                    await store.UpsertItemAsync(row, cancellationToken);
                    await RebasePendingOperationsAsync(userKey, itemId, nextVersion, cancellationToken);
                }

                return;
            }

            var awaiting = row.AwaitingServerCreate;
            var updated = BoardLocalRow.FromModel(userKey, serverItem, awaiting);
            updated.UserKey = row.UserKey;
            await store.UpsertItemAsync(updated, cancellationToken);
            _cache.UpdateAfterMutation(serverItem);

            // Later pending operations for the same item were built against the version
            // that this one replaced. Rebase them onto the new version so sequential
            // edits on one item apply on top instead of conflicting one after another.
            if (serverItem.ServerUpdatedAtUtc is { } serverVersion)
            {
                await RebasePendingOperationsAsync(userKey, itemId, serverVersion, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DropGhostAndRefreshMirrorAsync(Guid itemId, string userKey, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await store.FindItemAsync(userKey, itemId, cancellationToken) is null)
            {
                return;
            }

            await store.DeleteItemAsync(userKey, itemId, cancellationToken);
            _cache.Invalidate();
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            var snapshot = await remote.GetSnapshotAsync(cancellationToken);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await ReplaceMirrorAsync(userKey, snapshot, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Ghost mirror refresh skipped after dropping {ItemId}.", itemId);
        }
    }

    private static void ApplyLocalToggle(BoardLocalRow row, DateOnly today)
    {
        switch (row.Section)
        {
            case BoardSection.Habit:
                row.IsCompleted = !row.IsCompleted;
                break;
            case BoardSection.Daily:
                {
                    (row.DailyLastCompletedOn, row.IsCompleted) = DailySchedule.ToggleForToday(
                        row.DailyLastCompletedOn, row.IsCompleted, today);
                    row.DailyPostponedUntil = null;
                    row.DailyPostponedFrom = null;
                    row.DailySkippedOn = null;
                    break;
                }
            case BoardSection.Todo:
                {
                    if (TodoRepeatSchedule.RollForwardDueDate(
                            row.IsCompleted,
                            row.TodoDueDate,
                            row.TodoRepeat,
                            row.TodoRepeatInterval,
                            row.TodoLastCompletedOn,
                            row.TodoRepeatEndDate,
                            today,
                            row.TodoRepeatAnchorDay) is { } due)
                    {
                        row.IsCompleted = false;
                        row.TodoDueDate = due;
                        row.TodoLastCompletedOn = null;
                    }

                    row.IsCompleted = !row.IsCompleted;
                    row.TodoLastCompletedOn = row.IsCompleted ? today : null;
                    break;
                }
        }
    }

    private static BoardOutboxEntry BuildOutboxEntry(
        string userKey,
        BoardOutboxOperationKind kind,
        object payload,
        BoardLocalRow? baseRow = null)
    {
        return new BoardOutboxEntry
        {
            OperationId = Guid.NewGuid(),
            UserKey = userKey,
            Kind = kind,
            PayloadJson = SharedJson.SerializeObject(payload),
            BaseItemJson = baseRow is null ? null : SharedJson.Serialize(baseRow),
            CreatedAtUtc = DateTime.UtcNow
        };
    }

    private async Task<bool> TryCoalesceDeletePendingCreateAsync(IBoardLocalStore local, string userKey, Guid itemId,
        CancellationToken cancellationToken)
    {
        var pending = await local.ListOutboxAsync(userKey, cancellationToken);

        foreach (var row in pending.Where(o => o.Kind == BoardOutboxOperationKind.Create))
        {
            var p = SharedJson.Deserialize<CreateOutboxPayload>(row.PayloadJson);
            if (p?.ClientItemId != itemId)
            {
                continue;
            }

            // The create may already be on the wire, or an earlier attempt may have reached the
            // server before its response was lost. In both cases the delete has to travel as a
            // real operation. The create is retried, acknowledged, and remapped to the server id,
            // and the queued delete then removes the server row.
            if (_inFlightOutboxOperations.Contains(row.OperationId) || row.AttemptCount > 0)
            {
                return false;
            }

            // The server has never seen this item. Remove every pending operation for it, not
            // just the create, so no orphan operation is later sent with an unknown id.
            foreach (var op in pending.Where(o => o.OperationId != row.OperationId
                && !_inFlightOutboxOperations.Contains(o.OperationId)
                && BoardOutboxReferencedIds.ReferencesItem(o.Kind, o.PayloadJson, itemId)))
            {
                await local.DeleteOutboxAsync(op.OperationId, cancellationToken);
            }

            await local.DeleteOutboxAsync(row.OperationId, cancellationToken);
            await local.DeleteItemAsync(userKey, itemId, cancellationToken);
            return true;
        }

        return false;
    }
}
