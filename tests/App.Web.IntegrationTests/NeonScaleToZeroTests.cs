using App.Web.DependencyInjection;
using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using NSubstitute;

namespace App.Web.IntegrationTests;

public sealed class NeonScaleToZeroTests
{
    [Fact]
    public void Cross_instance_notifications_default_to_noop_and_skip_listener()
    {
        var services = BuildAppServices(enableCrossInstance: null);

        services.Should().Contain(d =>
            d.ServiceType == typeof(ICacheInvalidationPublisher)
            && d.ImplementationType == typeof(NoOpCacheInvalidationPublisher));
        services.Should().Contain(d =>
            d.ServiceType == typeof(IBoardFanoutPublisher)
            && d.ImplementationType == typeof(NoOpBoardFanoutPublisher));
        services.Should().NotContain(d =>
            d.ServiceType == typeof(IHostedService)
            && d.ImplementationType == typeof(CacheInvalidationListener));
    }

    [Fact]
    public void Cross_instance_notifications_register_postgres_publishers_and_listener_when_enabled()
    {
        var services = BuildAppServices(enableCrossInstance: true);

        services.Should().Contain(d =>
            d.ServiceType == typeof(ICacheInvalidationPublisher)
            && d.ImplementationType == typeof(PostgresCacheInvalidationPublisher));
        services.Should().Contain(d =>
            d.ServiceType == typeof(IBoardFanoutPublisher)
            && d.ImplementationType == typeof(PostgresBoardFanoutPublisher));
        services.Should().Contain(d =>
            d.ServiceType == typeof(IHostedService)
            && d.ImplementationType == typeof(CacheInvalidationListener));
    }

    [Fact]
    public void Board_maintenance_defaults_to_24_hour_interval()
    {
        new BoardMaintenanceOptions().Interval.Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    public async Task Demo_guest_clone_activity_tracker_waits_until_marked_and_goes_idle_when_cleared()
    {
        var tracker = new DemoGuestCloneActivityTracker();
        tracker.HasActiveWork.Should().BeFalse();

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Func<Task> waitWhileIdle = () => tracker.WaitForActivityAsync(cts.Token);
        await waitWhileIdle.Should().ThrowAsync<OperationCanceledException>();

        tracker.MarkCloneCreated();
        tracker.HasActiveWork.Should().BeTrue();

        await tracker.WaitForActivityAsync(CancellationToken.None);

        tracker.MarkIdleIfNoClonesRemaining(remainingClones: 2);
        tracker.HasActiveWork.Should().BeTrue();

        tracker.MarkIdleIfNoClonesRemaining(remainingClones: 0);
        tracker.HasActiveWork.Should().BeFalse();
    }

    [Fact]
    public void Calendar_feed_cache_serves_hits_and_evicts_on_user_or_board_invalidation()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());
        var cache = new CalendarFeedCache(memory);
        var snapshotCache = new MemoryCacheStore<CachedBoardSnapshot>(memory, "snapshot:", TimeSpan.FromMinutes(5));
        var streakCache = new MemoryCacheStore<CachedStreakMap>(memory, "streak:", TimeSpan.FromMinutes(5));
        using var statsCache = new ActivityStatisticsCache();
        var invalidator = new BoardCacheInvalidator(snapshotCache, statsCache, streakCache, cache);

        var userId = Guid.NewGuid();
        var tokenHash = "ABC123HASH";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var entry = new CachedCalendarFeed(userId, "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n", today);

        cache.Set(tokenHash, entry);
        cache.TryGetCurrent(tokenHash, out var hit).Should().BeTrue();
        hit.Should().Be(entry);

        cache.Set(tokenHash, entry with { LocalToday = today.AddDays(-1) });
        cache.TryGetCurrent(tokenHash, out _).Should().BeFalse("a rolled-over day must miss the cache");

        cache.Set(tokenHash, entry);
        invalidator.InvalidateBoardOnly(userId);
        cache.TryGetCurrent(tokenHash, out _).Should().BeFalse("board invalidation must evict the user's cached calendar");

        cache.Set(tokenHash, entry);
        cache.InvalidateUser(userId);
        cache.TryGetCurrent(tokenHash, out _).Should().BeFalse("rotating or revoking a feed token must evict cached output");
    }

    private static ServiceCollection BuildAppServices(bool? enableCrossInstance)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=habitinatordb;Username=postgres"
        };
        if (enableCrossInstance.HasValue)
        {
            values["Postgres:EnableCrossInstanceNotifications"] = enableCrossInstance.Value ? "true" : "false";
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
        var env = Substitute.For<IWebHostEnvironment>();
        env.EnvironmentName.Returns(Environments.Production);

        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton<IConfiguration>(config);
        services.AddApplicationServices(env, config);
        return services;
    }
}
