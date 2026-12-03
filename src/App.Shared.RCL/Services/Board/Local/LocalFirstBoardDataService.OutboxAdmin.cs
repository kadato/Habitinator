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

    /// <summary>Drops one queued operation so the sync details UI can clear a failed operation without wiping the queue.</summary>
    public async Task<bool> DiscardOutboxOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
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

            await store.DeleteOutboxAsync(operationId, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     Drops stuck operations that expired or exceeded the cap. The prune only
    ///     drops operations that already failed <see cref="QuarantineAfterAttempts" />
    ///     times, so it never shortens an active queue. The sync details UI already
    ///     offers a manual discard for these rows.
    /// </summary>
    private async Task PruneStaleOutboxAsync(string userKey, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (now - _lastOutboxPruneUtc < OutboxPruneInterval)
        {
            return;
        }

        _lastOutboxPruneUtc = now;

        var pending = await store.ListOutboxAsync(userKey, cancellationToken);
        var quarantined = pending
            .Where(o => o.AttemptCount >= QuarantineAfterAttempts)
            .OrderByDescending(o => o.LastAttemptUtc ?? o.CreatedAtUtc)
            .ThenByDescending(o => o.CreatedAtUtc)
            .ToList();
        if (quarantined.Count == 0)
        {
            return;
        }

        var stale = new List<BoardOutboxEntry>();
        for (var i = 0; i < quarantined.Count; i++)
        {
            var operation = quarantined[i];
            var lastTouched = operation.LastAttemptUtc ?? operation.CreatedAtUtc;
            if (i >= MaxQuarantinedOutboxOperations || now - lastTouched >= QuarantinedOutboxLifetime)
            {
                stale.Add(operation);
            }
        }

        foreach (var operation in stale)
        {
            await store.DeleteOutboxAsync(operation.OperationId, cancellationToken);
        }

        if (stale.Count > 0)
        {
            logger.LogWarning(
                "Removed {StaleCount} stuck outbox operations; the oldest was created at {OldestCreatedAtUtc:O}.",
                stale.Count,
                stale.Min(o => o.CreatedAtUtc));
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
                .Where(o => o.AttemptCount >= minAttempts)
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
