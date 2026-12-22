using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

using NSubstitute;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class CacheInvalidationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Notifier_invalidates_locally_and_publishes_for_other_instances()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var cachePublisher = Substitute.For<ICacheInvalidationPublisher>();
        var fanoutPublisher = Substitute.For<IBoardFanoutPublisher>();
        var hubFanout = Substitute.For<IBoardHubFanout>();
        var notifier = new BoardChangeNotifier(
            invalidator,
            cachePublisher,
            fanoutPublisher,
            hubFanout,
            NullLogger<BoardChangeNotifier>.Instance);
        var userId = Guid.NewGuid();

        await notifier.NotifyBoardChangedAsync(userId);

        invalidator.Received(1).Invalidate(userId);
        await cachePublisher.Received(1).PublishAsync(userId, Arg.Any<CancellationToken>());
        await fanoutPublisher.Received(1).PublishAsync(userId, Arg.Any<CancellationToken>());
        await hubFanout.Received(1).SendBoardChangedAsync(userId);
    }

    [Fact]
    public async Task Notifier_preserves_activity_stats_when_board_only_invalidated()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var cachePublisher = Substitute.For<ICacheInvalidationPublisher>();
        var fanoutPublisher = Substitute.For<IBoardFanoutPublisher>();
        var hubFanout = CreateHubFanout();
        var notifier = new BoardChangeNotifier(
            invalidator,
            cachePublisher,
            fanoutPublisher,
            hubFanout,
            NullLogger<BoardChangeNotifier>.Instance);
        var userId = Guid.NewGuid();

        await notifier.NotifyBoardChangedAsync(userId, invalidateActivityStats: false);

        invalidator.Received(1).InvalidateBoardOnly(userId);
        invalidator.DidNotReceive().Invalidate(userId);
        await cachePublisher.Received(1).PublishBoardOnlyAsync(userId, Arg.Any<CancellationToken>());
        await cachePublisher.DidNotReceive().PublishAsync(userId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void BoardCacheInvalidator_preserves_activity_stats_on_board_only_invalidation()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var snapshotCache = new MemoryCacheStore<CachedBoardSnapshot>(memory, "snapshot:", TimeSpan.FromMinutes(5));
        var streakCache = new MemoryCacheStore<CachedStreakMap>(memory, "streak:", TimeSpan.FromMinutes(5));
        using var statsCache = new ActivityStatisticsCache();
        var invalidator = new BoardCacheInvalidator(snapshotCache, statsCache, streakCache);
        var userId = Guid.NewGuid();
        snapshotCache.Set(userId, new CachedBoardSnapshot(new([], [], []), new DateOnly(2026, 1, 1), null, null));
        streakCache.Set(userId, new CachedStreakMap([], new DateOnly(2026, 1, 1), null, null));
        statsCache.GetOrCreate(userId).DayContext = (TimeSpan.Zero, "UTC");

        invalidator.InvalidateBoardOnly(userId);

        snapshotCache.TryGet(userId, out _).Should().BeFalse();
        streakCache.TryGet(userId, out _).Should().BeFalse();
        statsCache.GetOrCreate(userId).DayContext.Should().NotBeNull();
    }

    [Fact]
    public async Task A_publish_failure_still_invalidates_the_local_caches()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var cachePublisher = Substitute.For<ICacheInvalidationPublisher>();
        var fanoutPublisher = Substitute.For<IBoardFanoutPublisher>();
        var hubFanout = CreateHubFanout();
        var notifier = new BoardChangeNotifier(
            invalidator,
            cachePublisher,
            fanoutPublisher,
            hubFanout,
            NullLogger<BoardChangeNotifier>.Instance);
        var userId = Guid.NewGuid();
        cachePublisher.PublishAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("database unavailable")));

        await notifier.NotifyBoardChangedAsync(userId);

        invalidator.Received(1).Invalidate(userId);
        await fanoutPublisher.Received(1).PublishAsync(userId, Arg.Any<CancellationToken>());
        await hubFanout.Received(1).SendBoardChangedAsync(userId);
    }

    [Fact]
    public async Task Listener_receives_a_published_user_id()
    {
        var invalidator = new RecordingInvalidator();
        var hubFanout = Substitute.For<IBoardHubFanout>();
        var listener = new CacheInvalidationListener(
            factory.Services.GetRequiredService<IConfiguration>(),
            invalidator,
            hubFanout,
            new WebInstanceId(),
            NullLogger<CacheInvalidationListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            var publisher = new PostgresCacheInvalidationPublisher(
                factory.Services.GetRequiredService<NpgsqlDataSource>());
            var userId = Guid.NewGuid();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !invalidator.Received(userId))
            {
                await publisher.PublishAsync(userId);
                await Task.Delay(100);
            }

            invalidator.Received(userId).Should().BeTrue("the listener must apply a notification from another instance");
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
            listener.Dispose();
        }
    }

    [Fact]
    public async Task Listener_rebroadcasts_a_board_fanout_from_another_instance()
    {
        var hubFanout = Substitute.For<IBoardHubFanout>();
        var listener = new CacheInvalidationListener(
            factory.Services.GetRequiredService<IConfiguration>(),
            Substitute.For<IBoardCacheInvalidator>(),
            hubFanout,
            new WebInstanceId(),
            NullLogger<CacheInvalidationListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            var publisher = new PostgresBoardFanoutPublisher(
                factory.Services.GetRequiredService<NpgsqlDataSource>(),
                new WebInstanceId());
            var userId = Guid.NewGuid();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !hubFanout.ReceivedCalls().Any())
            {
                await publisher.PublishAsync(userId);
                await Task.Delay(100);
            }

            await hubFanout.Received(1).SendBoardChangedAsync(userId);
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
            listener.Dispose();
        }
    }

    [Fact]
    public async Task Listener_ignores_the_fanout_it_published_itself()
    {
        var hubFanout = Substitute.For<IBoardHubFanout>();
        var instanceId = new WebInstanceId();
        var listener = new CacheInvalidationListener(
            factory.Services.GetRequiredService<IConfiguration>(),
            Substitute.For<IBoardCacheInvalidator>(),
            hubFanout,
            instanceId,
            NullLogger<CacheInvalidationListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            var publisher = new PostgresBoardFanoutPublisher(
                factory.Services.GetRequiredService<NpgsqlDataSource>(),
                instanceId);
            var otherPublisher = new PostgresBoardFanoutPublisher(
                factory.Services.GetRequiredService<NpgsqlDataSource>(),
                new WebInstanceId());
            var ownUserId = Guid.NewGuid();
            var otherUserId = Guid.NewGuid();

            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline && !hubFanout.ReceivedCalls().Any())
            {
                await publisher.PublishAsync(ownUserId);

                // A notification from another instance follows the listener's own one, so receiving
                // it means the listener already skipped its own.
                await otherPublisher.PublishAsync(otherUserId);
                await Task.Delay(100);
            }

            await hubFanout.Received(1).SendBoardChangedAsync(otherUserId);
            await hubFanout.DidNotReceive().SendBoardChangedAsync(ownUserId);
        }
        finally
        {
            await listener.StopAsync(CancellationToken.None);
            listener.Dispose();
        }
    }

    [Fact]
    public void Fanout_payload_round_trips_the_user_and_instance()
    {
        var userId = Guid.NewGuid();

        BoardFanoutPayload.TryParse(
                BoardFanoutPayload.Format(userId, "instance-a"),
                out var parsedUserId,
                out var instanceId)
            .Should().BeTrue();

        parsedUserId.Should().Be(userId);
        instanceId.Should().Be("instance-a");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid|instance")]
    [InlineData("c0e4a1b6-1d54-4c97-9c7f-4b4a4a7b6f5e")]
    [InlineData("c0e4a1b6-1d54-4c97-9c7f-4b4a4a7b6f5e|")]
    public void Fanout_payload_rejects_unreadable_values(string payload)
    {
        BoardFanoutPayload.TryParse(payload, out _, out _).Should().BeFalse();
    }

    [Fact]
    public async Task Notifier_excludes_originating_signalr_connection_when_header_is_present()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var cachePublisher = Substitute.For<ICacheInvalidationPublisher>();
        var fanoutPublisher = Substitute.For<IBoardFanoutPublisher>();
        var hubFanout = Substitute.For<IBoardHubFanout>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Board-Hub-Connection-Id"] = "conn-123";
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        var notifier = new BoardChangeNotifier(
            invalidator,
            cachePublisher,
            fanoutPublisher,
            hubFanout,
            NullLogger<BoardChangeNotifier>.Instance,
            accessor);
        var userId = Guid.NewGuid();

        await notifier.NotifyBoardChangedAsync(userId);

        await hubFanout.Received(1).SendBoardChangedAsync(userId, "conn-123");
        await hubFanout.DidNotReceive().SendBoardChangedAsync(userId);
    }

    [Fact]
    public async Task MemoryCacheStore_coalesces_concurrent_misses_and_guards_against_invalidation()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var store = new MemoryCacheStore<string>(memory, "test:", TimeSpan.FromMinutes(5));
        var key = Guid.NewGuid();
        var calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 8).Select(_ => store.GetOrCreateAsync(
            key,
            isValid: null,
            async _ =>
            {
                Interlocked.Increment(ref calls);
                started.TrySetResult();
                await release.Task;
                return "stale-value";
            })).ToArray();

        await started.Task;
        store.Invalidate(key);
        release.SetResult();

        var results = await Task.WhenAll(tasks);
        calls.Should().Be(1, "concurrent cache misses must share one factory invocation");
        results.Should().AllSatisfy(r => r.Value.Should().Be("stale-value"));
        store.TryGet(key, out _).Should().BeFalse("an invalidated in-flight load must not repopulate the cache");
    }

    private static IBoardHubFanout CreateHubFanout()
    {
        var hubFanout = Substitute.For<IBoardHubFanout>();
        hubFanout.SendBoardChangedAsync(Arg.Any<Guid>()).Returns(Task.CompletedTask);
        return hubFanout;
    }

    private sealed class RecordingInvalidator : IBoardCacheInvalidator
    {
        private readonly Lock _lock = new();
        private readonly HashSet<Guid> _ids = [];

        public void Invalidate(Guid userId)
        {
            lock (_lock)
            {
                _ids.Add(userId);
            }
        }

        public bool Received(Guid userId)
        {
            lock (_lock)
            {
                return _ids.Contains(userId);
            }
        }
    }
}
