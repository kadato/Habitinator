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
