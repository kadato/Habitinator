using Npgsql;

namespace App.Web.Services;

public static class CacheInvalidationChannel
{
    public const string Name = "habitinator_cache";
}

/// <summary>Drops the per-user board and statistics caches for one user in this process.</summary>
public interface IBoardCacheInvalidator
{
    void Invalidate(Guid userId);

    void InvalidateBoardOnly(Guid userId) => Invalidate(userId);
}

public sealed class BoardCacheInvalidator(
    MemoryCacheStore<CachedBoardSnapshot> snapshotCache,
    ActivityStatisticsCache statsCache,
    MemoryCacheStore<CachedStreakMap> streakCache,
    CalendarFeedCache? calendarFeedCache = null) : IBoardCacheInvalidator
{
    public void Invalidate(Guid userId)
    {
        InvalidateBoardOnly(userId);
        statsCache.Invalidate(userId);
    }

    public void InvalidateBoardOnly(Guid userId)
    {
        snapshotCache.Invalidate(userId);
        streakCache.Invalidate(userId);
        calendarFeedCache?.InvalidateUser(userId);
    }
}

/// <summary>Single-instance publisher that sends no PostgreSQL NOTIFY messages.</summary>
public sealed class NoOpCacheInvalidationPublisher : ICacheInvalidationPublisher
{
    public Task PublishAsync(Guid userId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PublishBoardOnlyAsync(Guid userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>Notifies every web instance that a user's caches are stale.</summary>
public interface ICacheInvalidationPublisher
{
    Task PublishAsync(Guid userId, CancellationToken cancellationToken = default);

    Task PublishBoardOnlyAsync(Guid userId, CancellationToken cancellationToken = default) =>
        PublishAsync(userId, cancellationToken);
}

public sealed class PostgresCacheInvalidationPublisher(
    NpgsqlDataSource dataSource,
    WebInstanceId? instanceId = null) : ICacheInvalidationPublisher
{
    public Task PublishAsync(Guid userId, CancellationToken cancellationToken = default) =>
        PublishPayloadAsync(FormatPayload(userId.ToString("D")), cancellationToken);

    public Task PublishBoardOnlyAsync(Guid userId, CancellationToken cancellationToken = default) =>
        PublishPayloadAsync(FormatPayload($"{userId:D}:board"), cancellationToken);

    private string FormatPayload(string target) =>
        instanceId is { Value.Length: > 0 } ? $"{target}|{instanceId.Value}" : target;

    private async Task PublishPayloadAsync(string payload, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT pg_notify(@channel, @payload)");
        command.Parameters.AddWithValue("channel", CacheInvalidationChannel.Name);
        command.Parameters.AddWithValue("payload", payload);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
///     Listens for cache invalidations and board fanout from other web instances. The connection
///     uses the direct migration host when one is configured, because a pooled PostgreSQL endpoint
///     cannot hold a LISTEN session.
/// </summary>
public sealed class CacheInvalidationListener(
    IConfiguration configuration,
    IBoardCacheInvalidator invalidator,
    IBoardHubFanout hubFanout,
    WebInstanceId instanceId,
    ILogger<CacheInvalidationListener> logger) : BackgroundService
{
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string connectionString;
        try
        {
            connectionString = PostgresMigrationConnectionStrings.ResolveForMigrations(configuration);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification listener is disabled because no PostgreSQL connection is configured.");
            return;
        }

        var reconnectDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(connectionString, stoppingToken);
                reconnectDelay = TimeSpan.FromSeconds(1);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Notification listener disconnected. Reconnecting in {Delay}.",
                    reconnectDelay);
                try
                {
                    await Task.Delay(reconnectDelay, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                reconnectDelay = TimeSpan.FromSeconds(Math.Min(
                    reconnectDelay.TotalSeconds * 2,
                    MaxReconnectDelay.TotalSeconds));
            }
        }
    }

    private async Task ListenAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        connection.Notification += OnNotification;
        await connection.OpenAsync(cancellationToken);
        await ListenOnAsync(connection, CacheInvalidationChannel.Name, cancellationToken);
        await ListenOnAsync(connection, BoardFanoutChannel.Name, cancellationToken);

        logger.LogInformation(
            "Listening for cache invalidations on {CacheChannel} and board fanout on {FanoutChannel}.",
            CacheInvalidationChannel.Name,
            BoardFanoutChannel.Name);
        while (!cancellationToken.IsCancellationRequested)
        {
            await connection.WaitAsync(cancellationToken);
        }
    }

    private static async Task ListenOnAsync(
        NpgsqlConnection connection,
        string channel,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("LISTEN " + channel, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private void OnNotification(object? sender, NpgsqlNotificationEventArgs args)
    {
        if (string.Equals(args.Channel, CacheInvalidationChannel.Name, StringComparison.Ordinal))
        {
            var span = args.Payload.AsSpan();
            var sep = span.IndexOf('|');
            if (sep > 0 && sep < span.Length - 1)
            {
                if (span[(sep + 1)..].Equals(instanceId.Value, StringComparison.Ordinal))
                {
                    return;
                }

                span = span[..sep];
            }

            const string boardSuffix = ":board";
            if (span.EndsWith(boardSuffix, StringComparison.Ordinal)
                && Guid.TryParse(span[..^boardSuffix.Length], out var boardUserId))
            {
                invalidator.InvalidateBoardOnly(boardUserId);
                return;
            }

            if (Guid.TryParse(span, out var userId))
            {
                invalidator.Invalidate(userId);
                return;
            }

            logger.LogWarning("Ignored a cache invalidation with an unreadable payload.");
            return;
        }

        if (!string.Equals(args.Channel, BoardFanoutChannel.Name, StringComparison.Ordinal))
        {
            return;
        }

        if (!BoardFanoutPayload.TryParse(args.Payload, out var changedUserId, out var originInstanceId))
        {
            logger.LogWarning("Ignored a board fanout with an unreadable payload.");
            return;
        }

        // The publisher already sent the event to the clients connected to it.
        if (string.Equals(originInstanceId, instanceId.Value, StringComparison.Ordinal))
        {
            return;
        }

        _ = hubFanout.SendBoardChangedAsync(changedUserId);
    }
}
