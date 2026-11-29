using App.Shared.RCL.Hubs;
using App.Shared.RCL.Models;
using App.Web.Hubs;

using Microsoft.AspNetCore.SignalR;

namespace App.Web.Services;

public interface IBoardChangeNotifier
{
    Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class BoardChangeNotifier(
    IBoardCacheInvalidator cacheInvalidator,
    ICacheInvalidationPublisher invalidationPublisher,
    IHubContext<BoardHub> hub,
    ILogger<BoardChangeNotifier> logger) : IBoardChangeNotifier
{
    public async Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        cacheInvalidator.Invalidate(userId);

        // Other instances drop their caches through PostgreSQL. The mutation already
        // committed, so the publish gets its own short deadline instead of the request
        // token. A client that disconnects must not leave another instance stale.
        using var publishCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await invalidationPublisher.PublishAsync(userId, publishCts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cache invalidation publish failed for user {UserId}.", userId);
        }

        // Cache work is sync. The SignalR fanout runs in the background so a slow
        // client never blocks the mutating HTTP request.
        _ = SendAsync(userId);
    }

    private async Task SendAsync(Guid userId)
    {
        // Use SendCoreAsync with an empty arg list. SendAsync(hub, cancelToken) can bind to
        // SendAsync(string, object? arg1, CancellationToken) and pass the token as a hub payload, which
        // can fail serialization and surface as random save / API errors after DB commit.
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hub.Clients
                .Group(BoardHub.UserGroupName(userId))
                .SendCoreAsync(BoardHubClient.BoardChanged, [], cts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SignalR board change notification failed for user {UserId}.", userId);
            AppTelemetry.RecordFanoutFailure();
        }
    }
}
