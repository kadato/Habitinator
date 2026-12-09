using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class OfflineActivityStatisticsProviderTests
{
    [Fact]
    public async Task OverviewCache_IsNotReusedWhenTheUserChanges()
    {
        var itemId = Guid.NewGuid();
        var snapshot = new BoardSnapshot(
            [new HabitItem { Id = itemId, Title = "Read", CreatedAtUtc = DateTimeOffset.UtcNow }],
            [],
            []);
        var board = Substitute.For<IBoardReadService>();
        board.TryGetCachedSnapshot(out Arg.Any<BoardSnapshot?>())
            .Returns(call =>
            {
                call[0] = snapshot;
                return true;
            });

        var users = new FakeUserKeys("A@LOCAL");
        var events = new FakeEventStore
        {
            Events =
            [
                new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, itemId, null, null)
            ]
        };

        var services = new ServiceCollection();
        services.AddSingleton(board);
        services.AddSingleton<ICurrentUserKeyProvider>(users);
        using var provider = services.BuildServiceProvider();
        using var offline = new OfflineActivityStatisticsProvider(
            provider,
            events,
            NullLogger<OfflineActivityStatisticsProvider>.Instance);

        var first = await offline.BuildOverviewAsync(null, null);
        first.Dashboard.TotalFocusMinutes.Should().Be(0);

        // Same event count, board, and day. Only the user and the event payload changed.
        users.Key = "B@LOCAL";
        events.Events =
        [
            new(DateTimeOffset.UtcNow, ActivityEventType.TimerSession, itemId, 60, null)
        ];

        var second = await offline.BuildOverviewAsync(null, null);
        second.Dashboard.TotalFocusMinutes.Should().Be(1);
    }

    [Fact]
    public async Task BuildOverviewAsync_DisposesScopedAsyncOnlyBoardServiceWithoutThrowing()
    {
        var itemId = Guid.NewGuid();
        var snapshot = new BoardSnapshot(
            [new HabitItem { Id = itemId, Title = "Read", CreatedAtUtc = DateTimeOffset.UtcNow }],
            [],
            []);
        var asyncBoard = new AsyncDisposableBoardReadService(snapshot);
        var events = new FakeEventStore
        {
            Events =
            [
                new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, itemId, null, null)
            ]
        };

        var services = new ServiceCollection();
        services.AddScoped<IBoardReadService>(_ => asyncBoard);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var offline = new OfflineActivityStatisticsProvider(
            provider,
            events,
            NullLogger<OfflineActivityStatisticsProvider>.Instance);

        var overview = await offline.BuildOverviewAsync(null, null);

        overview.HabitContributions.Graphs.Should().ContainSingle(g => g.BoardItemId == itemId);
        asyncBoard.DisposedAsync.Should().BeTrue();
    }

    [Fact]
    public async Task BuildOverviewAsync_CacheHitSkipsGetAllClone_WhenLocalActivityEventStoreUnchanged()
    {
        var itemId = Guid.NewGuid();
        var snapshot = new BoardSnapshot(
            [new HabitItem { Id = itemId, Title = "Read", CreatedAtUtc = DateTimeOffset.UtcNow }],
            [],
            []);
        var board = Substitute.For<IBoardReadService>();
        board.TryGetCachedSnapshot(out Arg.Any<BoardSnapshot?>())
            .Returns(call =>
            {
                call[0] = snapshot;
                return true;
            });

        var backing = new InMemoryActivityEventLocalStore();
        using var eventStore = new LocalActivityEventStore(backing);
        await eventStore.AppendAsync(new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, itemId, null, null));

        var services = new ServiceCollection();
        services.AddSingleton(board);
        await using var provider = services.BuildServiceProvider();
        using var offline = new OfflineActivityStatisticsProvider(
            provider,
            eventStore,
            NullLogger<OfflineActivityStatisticsProvider>.Instance);

        var first = await offline.BuildOverviewAsync(null, null);
        first.Dashboard.TotalEvents.Should().Be(1);

        var second = await offline.BuildOverviewAsync(null, null);
        second.Should().BeSameAs(first);

        await eventStore.AppendAsync(new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, itemId, null, null));
        var afterAppend = await offline.BuildOverviewAsync(null, null);
        afterAppend.Dashboard.TotalEvents.Should().Be(2);

        await eventStore.ClearAsync();
        var afterClear = await offline.BuildOverviewAsync(null, null);
        afterClear.Dashboard.TotalEvents.Should().Be(0);
    }

    private sealed class AsyncDisposableBoardReadService(BoardSnapshot boardSnapshot) : IBoardReadService, IAsyncDisposable
    {
        public bool DisposedAsync { get; private set; }

        public bool TryGetCachedSnapshot(out BoardSnapshot? snapshot)
        {
            snapshot = null;
            return false;
        }

        public Task<BoardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(boardSnapshot);

        public Task<BoardItem?> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
            Task.FromResult<BoardItem?>(null);

        public Task<BoardSnapshot> GetArchivedSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BoardSnapshot([], [], []));

        public Task<Dictionary<Guid, int>> GetStreakMapAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Dictionary<Guid, int>());

        public ValueTask DisposeAsync()
        {
            DisposedAsync = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeUserKeys(string key) : ICurrentUserKeyProvider
    {
        public string? Key { get; set; } = key;

        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Key);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeEventStore : IActivityEventStore
    {
        public List<UserActivityEventRecord> Events { get; set; } = [];

        public Task AppendAsync(UserActivityEventRecord record, CancellationToken cancellationToken = default)
        {
            Events.Add(record);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<UserActivityEventRecord>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserActivityEventRecord>>([.. Events]);

        public Task<IReadOnlyList<UserActivityEventRecord>> GetInRangeAsync(
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserActivityEventRecord>>(
                [.. Events.Where(e => e.OccurredAtUtc >= fromUtc && e.OccurredAtUtc < toUtc)]);

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Events.Clear();
            return Task.CompletedTask;
        }

#pragma warning disable CS0067 // The test drives the store directly.
        public event EventHandler<UserActivityEventRecord>? Appended;
#pragma warning restore CS0067
    }
}
