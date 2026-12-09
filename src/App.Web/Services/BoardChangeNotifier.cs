namespace App.Web.Services;

public interface IBoardChangeNotifier
{
    Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default);

    Task NotifyBoardChangedAsync(
        Guid userId,
        bool invalidateActivityStats,
        CancellationToken cancellationToken = default) =>
        NotifyBoardChangedAsync(userId, cancellationToken);
}

public sealed class BoardChangeNotifier(
    IBoardCacheInvalidator cacheInvalidator,
    ICacheInvalidationPublisher invalidationPublisher,
    IBoardFanoutPublisher fanoutPublisher,
    IBoardHubFanout hubFanout,
    ILogger<BoardChangeNotifier> logger,
    IHttpContextAccessor? httpContextAccessor = null) : IBoardChangeNotifier
{
    private const string ConnectionIdHeader = "X-Board-Hub-Connection-Id";

    public Task NotifyBoardChangedAsync(Guid userId, CancellationToken cancellationToken = default) =>
        NotifyBoardChangedAsync(userId, invalidateActivityStats: true, cancellationToken);

    public Task NotifyBoardChangedAsync(
        Guid userId,
        bool invalidateActivityStats,
        CancellationToken cancellationToken = default)
    {
        if (invalidateActivityStats)
        {
            cacheInvalidator.Invalidate(userId);
        }
        else
        {
            cacheInvalidator.InvalidateBoardOnly(userId);
        }

        var excludedConnectionId = httpContextAccessor?.HttpContext?.Request.Headers[ConnectionIdHeader].FirstOrDefault();

        // The mutation and this process's cache invalidation are already done.
        // Cross-instance pg_notify publishes and SignalR fanout run in the background,
        // so mutations never wait for notification round-trips.
        _ = PublishSafelyAsync(
            "Cache invalidation",
            token => invalidateActivityStats
                ? invalidationPublisher.PublishAsync(userId, token)
                : invalidationPublisher.PublishBoardOnlyAsync(userId, token),
            userId);
        _ = PublishSafelyAsync(
            "Board fanout",
            token => fanoutPublisher.PublishAsync(userId, token),
            userId);

        _ = string.IsNullOrWhiteSpace(excludedConnectionId)
            ? hubFanout.SendBoardChangedAsync(userId)
            : hubFanout.SendBoardChangedAsync(userId, excludedConnectionId);

        return Task.CompletedTask;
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
