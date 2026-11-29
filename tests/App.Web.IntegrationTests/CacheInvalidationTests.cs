using App.Shared.RCL.Hubs;
using App.Web.Hubs;
using App.Web.Services;

using FluentAssertions;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

namespace App.Web.IntegrationTests;

[Collection(nameof(IntegrationCollection))]
public sealed class CacheInvalidationTests(PostgresWebAppFactory factory)
{
    [Fact]
    public async Task Notifier_invalidates_locally_and_publishes_for_other_instances()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var publisher = Substitute.For<ICacheInvalidationPublisher>();
        var (hub, group) = CreateHub();
        var notifier = new BoardChangeNotifier(
            invalidator,
            publisher,
            hub,
            NullLogger<BoardChangeNotifier>.Instance);
        var userId = Guid.NewGuid();

        await notifier.NotifyBoardChangedAsync(userId);

        invalidator.Received(1).Invalidate(userId);
        await publisher.Received(1).PublishAsync(userId, Arg.Any<CancellationToken>());
        await group.Received(1).SendCoreAsync(
            BoardHubClient.BoardChanged,
            Arg.Any<object?[]>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_publish_failure_still_invalidates_the_local_caches()
    {
        var invalidator = Substitute.For<IBoardCacheInvalidator>();
        var publisher = Substitute.For<ICacheInvalidationPublisher>();
        var (hub, _) = CreateHub();
        var notifier = new BoardChangeNotifier(
            invalidator,
            publisher,
            hub,
            NullLogger<BoardChangeNotifier>.Instance);
        var userId = Guid.NewGuid();
        publisher.PublishAsync(userId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("database unavailable")));

        await notifier.NotifyBoardChangedAsync(userId);

        invalidator.Received(1).Invalidate(userId);
    }

    [Fact]
    public async Task Listener_receives_a_published_user_id()
    {
        var invalidator = new RecordingInvalidator();
        var listener = new CacheInvalidationListener(
            factory.Services.GetRequiredService<IConfiguration>(),
            invalidator,
            NullLogger<CacheInvalidationListener>.Instance);

        await listener.StartAsync(CancellationToken.None);
        try
        {
            var publisher = factory.Services.GetRequiredService<ICacheInvalidationPublisher>();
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

    private static (IHubContext<BoardHub> Hub, IClientProxy Group) CreateHub()
    {
        var hub = Substitute.For<IHubContext<BoardHub>>();
        var clients = Substitute.For<IHubClients>();
        var group = Substitute.For<IClientProxy>();
        hub.Clients.Returns(clients);
        clients.Group(Arg.Any<string>()).Returns(group);
        group.SendCoreAsync(Arg.Any<string>(), Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return (hub, group);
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
