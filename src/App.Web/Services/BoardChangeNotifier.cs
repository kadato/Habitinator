namespace App.Web.Services;

public interface IBoardChangeNotifier
{
    Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class BoardChangeNotifier(
    IBoardCacheInvalidator cacheInvalidator,
    ICacheInvalidationPublisher invalidationPublisher,
    IBoardFanoutPublisher fanoutPublisher,
    IBoardHubFanout hubFanout,
    ILogger<BoardChangeNotifier> logger) : IBoardChangeNotifier
{
    public async Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        cacheInvalidator.Invalidate(userId);

        // The mutation already committed, so each publish gets its own short deadline instead of the
        // request token. A client that disconnects must not leave another instance stale. The two
        // publishes are independent, so they run at the same time instead of one after the other.
        await Task.WhenAll(
            PublishSafelyAsync(
                "Cache invalidation",
                token => invalidationPublisher.PublishAsync(userId, token),
                userId),
            PublishSafelyAsync(
                "Board fanout",
                token => fanoutPublisher.PublishAsync(userId, token),
                userId));

        // The SignalR send runs in the background so a slow client never blocks the mutating
        // HTTP request.
        _ = hubFanout.SendBoardChangedAsync(userId);
    }

    private async Task PublishSafelyAsync(
        string what,
        Func<CancellationToken, Task> publish,
        Guid userId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await publish(cts.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{What} publish failed for user {UserId}.", what, userId);
        }
    }
}
