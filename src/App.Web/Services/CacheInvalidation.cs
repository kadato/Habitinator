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
}

public sealed class BoardCacheInvalidator(
    MemoryCacheStore<CachedBoardSnapshot> snapshotCache,
    ActivityStatisticsCache statsCache,
    MemoryCacheStore<CachedStreakMap> streakCache) : IBoardCacheInvalidator
{
    public void Invalidate(Guid userId)
    {
        snapshotCache.Invalidate(userId);
        statsCache.Invalidate(userId);
        streakCache.Invalidate(userId);
    }
}

/// <summary>Notifies every web instance that a user's caches are stale.</summary>
public interface ICacheInvalidationPublisher
{
    Task PublishAsync(Guid userId, CancellationToken cancellationToken = default);
}

public sealed class PostgresCacheInvalidationPublisher(NpgsqlDataSource dataSource) : ICacheInvalidationPublisher
{
    public async Task PublishAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var command = dataSource.CreateCommand("SELECT pg_notify(@channel, @payload)");
        command.Parameters.AddWithValue("channel", CacheInvalidationChannel.Name);
        command.Parameters.AddWithValue("payload", userId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
///     Listens for cache invalidations from other web instances. The connection uses the direct
///     migration host when one is configured, because a pooled PostgreSQL endpoint cannot hold
///     a LISTEN session.
/// </summary>
public sealed class CacheInvalidationListener(
    IConfiguration configuration,
    IBoardCacheInvalidator invalidator,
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
            logger.LogWarning(ex, "Cache invalidation listener is disabled because no PostgreSQL connection is configured.");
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
                    "Cache invalidation listener disconnected. Reconnecting in {Delay}.",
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
        await using (var command = new NpgsqlCommand("LISTEN " + CacheInvalidationChannel.Name, connection))
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        logger.LogInformation("Listening for cache invalidations on channel {Channel}.", CacheInvalidationChannel.Name);
        while (!cancellationToken.IsCancellationRequested)
        {
            await connection.WaitAsync(cancellationToken);
        }
    }

    private void OnNotification(object? sender, NpgsqlNotificationEventArgs args)
    {
        if (Guid.TryParse(args.Payload, out var userId))
        {
            invalidator.Invalidate(userId);
            return;
        }

        logger.LogWarning("Ignored a cache invalidation with an unreadable payload.");
    }
}
