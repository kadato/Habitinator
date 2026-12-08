using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    /// <summary>The client deprioritizes operations that fail this many times, so one failed operation does not block newer ones. The entry stays on disk until the user discards it.</summary>
    public const int QuarantineAfterAttempts = 8;

    /// <summary>Upper bound on concurrent retro completion requests in one sync pass.</summary>
    public const int RetroCompletionBatchMaxSize = 16;

    /// <summary>Upper bound on concurrent requests in one same-kind batch.</summary>
    public const int IndependentBatchMaxSize = 8;

    public async Task<bool> TryDrainOneOutboxOperationAsync(CancellationToken cancellationToken = default)
    {
        var (_, success) = await DrainNextOutboxOperationAsync(null, cancellationToken);
        return success;
    }

    /// <summary>
    ///     Drains the next due operation, skipping ids already attempted in this pass.
    ///     A failed operation no longer stops newer ones for the rest of the pass.
    /// </summary>
    public async Task<OutboxDrainResult> TryDrainNextOutboxOperationAsync(
        ISet<Guid>? attempted,
        CancellationToken cancellationToken = default)
    {
        var (result, _) = await DrainNextOutboxOperationAsync(attempted, cancellationToken);
        return result;
    }

    private async Task<(OutboxDrainResult Result, bool Success)> DrainNextOutboxOperationAsync(
        ISet<Guid>? attempted,
        CancellationToken cancellationToken)
    {
        Guid operationId;

        await store.EnsureReadyAsync(cancellationToken);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return (OutboxDrainResult.None, false);
            }

            await EnsureUserScopeAsync(userKey, cancellationToken);

            var ordered = (await store.ListOutboxAsync(userKey, cancellationToken))
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.OperationId)
                .ToList();

            if (ordered.Count == 0)
            {
                return (OutboxDrainResult.None, false);
            }

            bool Available(BoardOutboxEntry entry) => attempted is null || !attempted.Contains(entry.OperationId);

            BoardOutboxEntry? pick = ordered.FirstOrDefault(o =>
                Available(o) && !IsQuarantined(o) && IsDue(o));

            pick ??= ordered.FirstOrDefault(o => Available(o) && IsDue(o));

            if (pick is null)
            {
                return (OutboxDrainResult.None, false);
            }

            operationId = pick.OperationId;
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            await ExecuteOutboxRemoteByIdAsync(operationId, remote, cancellationToken);
            await DropOutboxOperationAsync(operationId, cancellationToken);
            return (OutboxDrainResult.Drained, true);
        }
        catch (BoardRemoteConflictException ex)
        {
            var resolvedByRetry = await HandleRemoteConflictAsync(operationId, ex, cancellationToken);
            return (OutboxDrainResult.Drained, resolvedByRetry);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Outbox operation {OperationId} failed.", operationId);
            await RecordOutboxFailureAsync(operationId, ex.Message, IsTransientFailure(ex), cancellationToken);
            attempted?.Add(operationId);
            return (OutboxDrainResult.Failed, false);
        }
    }

    /// <summary>
    ///     Drains a run of retro completions for the same day in parallel.
    ///     A retro save queues one completion per daily. Draining them one by
    ///     one adds one round trip and one streak calculation on the server for
    ///     each daily after the dialog closes. The rows are independent, so the
    ///     entries can run in parallel without reordering other work.
    /// </summary>
    /// <returns>The number of operations that completed, or zero when no batch was eligible.</returns>
    public async Task<int> TryDrainRetroCompletionBatchAsync(
        int maxBatchSize,
        CancellationToken cancellationToken = default)
    {
        if (maxBatchSize < 2)
        {
            return 0;
        }

        maxBatchSize = Math.Min(maxBatchSize, RetroCompletionBatchMaxSize);
        await store.EnsureReadyAsync(cancellationToken);

        var batch = await CollectRetroCompletionBatchAsync(maxBatchSize, cancellationToken);
        if (batch.Count < 2)
        {
            return 0;
        }

        var results = await Task.WhenAll(
            batch.Select(operationId => DrainOneForBatchAsync(operationId, cancellationToken)));
        return results.Count(success => success);
    }

    private async Task<List<Guid>> CollectRetroCompletionBatchAsync(int maxBatchSize, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return [];
            }

            await EnsureUserScopeAsync(userKey, cancellationToken);
            var ordered = (await store.ListOutboxAsync(userKey, cancellationToken))
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.OperationId)
                .ToList();

            return SelectRetroCompletionBatch(ordered, maxBatchSize);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<Guid> SelectRetroCompletionBatch(IReadOnlyList<BoardOutboxEntry> ordered, int maxBatchSize)
    {
        List<Guid> batch = [];
        DateOnly? completedOn = null;
        var itemIds = new HashSet<Guid>();
        foreach (var entry in ordered)
        {
            if (batch.Count >= maxBatchSize
                || IsQuarantined(entry)
                || !IsDue(entry)
                || entry.Kind != BoardOutboxOperationKind.CompleteDailyForDate)
            {
                break;
            }

            var payload = ReadCompleteDailyPayload(entry.PayloadJson);
            if (payload is null)
            {
                break;
            }

            if (completedOn is null)
            {
                completedOn = payload.CompletedOn;
            }
            else if (completedOn != payload.CompletedOn)
            {
                break;
            }

            if (!itemIds.Add(payload.ItemId))
            {
                break;
            }

            batch.Add(entry.OperationId);
        }

        return batch;
    }

    private static CompleteDailyOutboxPayload? ReadCompleteDailyPayload(string payloadJson)
    {
        try
        {
            return SharedJson.Deserialize<CompleteDailyOutboxPayload>(payloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Drains a run of same-kind operations on distinct items in parallel.
    ///     Bulk archive, delete, move, and toggle commands queue one row per
    ///     item. Each operation changes a separate row, so sending the rows
    ///     together avoids one round trip per item. Creates stay in the ordered path.
    /// </summary>
    /// <returns>The number of operations that completed, or zero when no batch was eligible.</returns>
    public async Task<int> TryDrainIndependentBatchAsync(
        int maxBatchSize,
        CancellationToken cancellationToken = default)
    {
        if (maxBatchSize < 2)
        {
            return 0;
        }

        maxBatchSize = Math.Min(maxBatchSize, IndependentBatchMaxSize);
        await store.EnsureReadyAsync(cancellationToken);

        List<Guid> batch;
        BoardOutboxOperationKind? batchKind = null;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return 0;
            }

            await EnsureUserScopeAsync(userKey, cancellationToken);
            var ordered = (await store.ListOutboxAsync(userKey, cancellationToken))
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.OperationId)
                .ToList();

            batch = [];
            var itemIds = new HashSet<Guid>();
            foreach (var entry in ordered)
            {
                if (batch.Count >= maxBatchSize
                    || IsQuarantined(entry)
                    || !IsDue(entry)
                    || entry.Kind == BoardOutboxOperationKind.Create)
                {
                    break;
                }

                if (batchKind is null)
                {
                    batchKind = entry.Kind;
                }
                else if (entry.Kind != batchKind)
                {
                    break;
                }

                var itemId = BoardOutboxReferencedIds.ExtractItemId(entry.Kind, entry.PayloadJson);
                if (itemId is null || !itemIds.Add(itemId.Value))
                {
                    break;
                }

                batch.Add(entry.OperationId);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (batch.Count < 2)
        {
            return 0;
        }

        if (batchKind is BoardOutboxOperationKind.Delete or BoardOutboxOperationKind.Archive)
        {
            var bulkCount = await TryDrainBulkDeleteOrArchiveAsync(batchKind.Value, batch, cancellationToken);
            if (bulkCount > 0)
            {
                return bulkCount;
            }
        }

        var results = await Task.WhenAll(
            batch.Select(operationId => DrainOneForBatchAsync(operationId, cancellationToken)));
        return results.Count(success => success);
    }

    private async Task<int> TryDrainBulkDeleteOrArchiveAsync(
        BoardOutboxOperationKind kind,
        List<Guid> operationIds,
        CancellationToken cancellationToken)
    {
        List<(Guid OpId, BulkItemRef Ref)> ops = [];
        string? userKey;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
            if (userKey is null)
            {
                return 0;
            }

            foreach (var opId in operationIds)
            {
                var entry = await store.FindOutboxAsync(opId, cancellationToken);
                if (entry is null)
                {
                    continue;
                }

                var payload = SharedJson.Deserialize<SectionItemOutboxPayload>(entry.PayloadJson);
                if (payload is null)
                {
                    return 0;
                }

                ops.Add((opId, new BulkItemRef(payload.Section, payload.ItemId)));
                _inFlightOutboxOperations.Add(opId);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (ops.Count < 2)
        {
            await RemoveInFlightOperationsAsync(ops.Select(o => o.OpId));
            return 0;
        }

        try
        {
            var refs = ops.Select(o => o.Ref).ToList();
            if (kind == BoardOutboxOperationKind.Delete)
            {
                _ = await remote.DeleteItemsAsync(refs, cancellationToken);
            }
            else
            {
                var archived = await remote.ArchiveItemsAsync(refs, cancellationToken);
                foreach (var updated in archived)
                {
                    await PatchLocalAsync(updated.Id, userKey, updated, cancellationToken);
                }
            }

            await DropOutboxBatchAsync([.. ops.Select(o => o.OpId)], cancellationToken);
            return ops.Count;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Bulk outbox drain fell back to single-item dispatch.");
            return 0;
        }
        finally
        {
            await RemoveInFlightOperationsAsync(ops.Select(o => o.OpId));
        }
    }

    private async Task RemoveInFlightOperationsAsync(IEnumerable<Guid> operationIds)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            foreach (var opId in operationIds)
            {
                _inFlightOutboxOperations.Remove(opId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DropOutboxBatchAsync(IReadOnlyList<Guid> operationIds, CancellationToken cancellationToken)
    {
        if (operationIds.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.DeleteOutboxBatchAsync(operationIds, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     A failed operation is quarantined after repeated deterministic failures. A
    ///     transient network or server failure never quarantines it, no matter how many
    ///     times it retries.
    /// </summary>
    private static bool IsQuarantined(BoardOutboxEntry entry) =>
        entry.AttemptCount >= QuarantineAfterAttempts && !entry.LastFailureWasTransient;

    private static bool IsDue(BoardOutboxEntry entry)
    {
        if (entry.AttemptCount <= 0 || entry.LastAttemptUtc is not { } last)
        {
            return true;
        }

        var wait = Backoff(entry.AttemptCount);
        return DateTime.UtcNow >= last + wait;
    }
}
