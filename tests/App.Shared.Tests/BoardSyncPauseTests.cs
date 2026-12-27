using System.Net;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

/// <summary>Covers the coordinator lifecycle and the Data saver pause. Automatic sync makes no network calls while Sync now still runs.</summary>
public sealed class BoardSyncPauseTests
{
    [Fact]
    public void SetPaused_RaisesChangedOnlyOnChange()
    {
        var status = new BoardSyncStatus();
        var raised = 0;
        status.Changed += (_, _) => raised++;

        status.SetPaused(true);
        status.IsPaused.Should().BeTrue();
        status.SetPaused(true);
        raised.Should().Be(1);
    }

    [Fact]
    public void ClearSyncState_PreservesPausedPreference()
    {
        var status = new BoardSyncStatus();
        status.SetPaused(true);
        status.SetPendingCount(3);

        status.ClearSyncState();

        status.IsPaused.Should().BeTrue();
        status.PendingCount.Should().Be(0);
    }

    [Fact]
    public void PausePreference_ReadsPersistedValue()
    {
        var store = new StubSettingsStore(new Dictionary<string, string>
        {
            [BoardSyncPausePreference.ModeStoreKey] = "paused"
        });
        var status = new BoardSyncStatus();

        _ = new BoardSyncPausePreference(status, store);

        status.IsPaused.Should().BeTrue();
    }

    [Fact]
    public void PausePreference_SetMode_PersistsAndRaisesEvent()
    {
        var store = new StubSettingsStore([]);
        var status = new BoardSyncStatus();
        var preference = new BoardSyncPausePreference(status, store);
        BoardSyncMode? seen = null;
        preference.ModeChanged += (_, mode) => seen = mode;

        preference.SetMode(BoardSyncMode.Paused);

        status.IsPaused.Should().BeTrue();
        store.Values[BoardSyncPausePreference.ModeStoreKey].Should().Be("paused");
        seen.Should().Be(BoardSyncMode.Paused);
    }

    [Fact]
    public async Task Start_waits_for_the_initial_load_before_the_first_pull()
    {
        var harness = new Harness();
        harness.Coordinator.Start();
        harness.Coordinator.Start();

        await Task.Delay(200);
        harness.Server.HitCount.Should().Be(0, "the loop waits for the first board load");

        harness.InitialLoad.MarkComplete();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && harness.Server.HitCount == 0)
        {
            await Task.Delay(25);
        }

        harness.Server.HitCount.Should().BeGreaterThan(0, "the first load releases the initial pull");
        harness.Coordinator.Dispose();
    }

    [Fact]
    public async Task Start_after_dispose_does_nothing()
    {
        var harness = new Harness();
        harness.Coordinator.Dispose();
        harness.InitialLoad.MarkComplete();

        harness.Coordinator.Start();
        await Task.Delay(200);

        harness.Server.HitCount.Should().Be(0, "a disposed coordinator must not start network work");
    }

    [Fact]
    public async Task AutomaticRun_WhenPaused_MakesNoNetworkCallsAndKeepsOutbox()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, ct);
        (await harness.Store.ListOutboxAsync(Harness.UserKey, ct)).Should().NotBeEmpty();
        harness.Status.SetPaused(true);

        await harness.Coordinator.RunPullAndDrainAsync(true, ct);

        harness.Server.HitCount.Should().Be(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey, ct)).Should().NotBeEmpty();
        harness.Status.SyncProblemMessage.Should().Be(BoardSyncCoordinator.PausedProblemMessage);
    }

    [Fact]
    public async Task AutomaticRun_WhenPaused_DoesNotSetSyncing()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var syncingSeen = false;
        harness.Status.Changed += (_, _) =>
        {
            if (harness.Status.IsSyncing)
            {
                syncingSeen = true;
            }
        };
        harness.Status.SetPaused(true);

        await harness.Coordinator.RunPullAndDrainAsync(true, ct);

        syncingSeen.Should().BeFalse();
        harness.Status.IsSyncing.Should().BeFalse();
    }

    [Fact]
    public async Task GetItem_WhenPaused_MakesNoNetworkCalls()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        harness.Status.SetPaused(true);

        var item = await harness.Board.GetItemAsync(Guid.NewGuid(), ct);

        item.Should().BeNull();
        harness.Server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task StatsOverview_WhenStatusPaused_BuildsLocallyWithoutNetwork()
    {
        using var fixture = await CreateStatsFixtureAsync("Read", status => status.SetPaused(true));
        var ct = CancellationToken.None;
        var expected = await fixture.Offline.BuildOverviewAsync(null, null, ct);
        fixture.Handler.Responder = _ => JsonResponse(HttpStatusCode.OK, expected);

        var actual = await fixture.Reader.GetOverviewAsync(null, null, ct);

        fixture.Handler.HitCount.Should().Be(0);
        JsonSerializer.Serialize(actual, JsonDefaults.Api).Should().Be(JsonSerializer.Serialize(expected, JsonDefaults.Api));
    }

    [Fact]
    public async Task SyncNow_WhenPaused_BypassesPauseAndDrainsOutbox()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        var serverTime = DateTimeOffset.UtcNow;
        await harness.Board.CreateItemAsync(BoardSection.Habit, "Read", id, ct);
        harness.Server.Responder = request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return JsonResponse(
                    HttpStatusCode.OK,
                    new TodoItem
                    {
                        Id = id,
                        Title = "Read",
                        ServerUpdatedAtUtc = serverTime,
                        CreatedAtUtc = serverTime,
                        SortOrder = 1,
                    });
            }

            return JsonResponse(HttpStatusCode.OK, new BoardSnapshot([], [], []));
        };
        harness.Status.SetPaused(true);

        await harness.Coordinator.SyncNowAsync(ct);

        harness.Server.HitCount.Should().BeGreaterThan(0);
        (await harness.Store.ListOutboxAsync(Harness.UserKey, ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task StreakMap_WhenPaused_MakesNoNetworkCallsAndUsesLocalCounters()
    {
        var harness = new Harness();
        var ct = CancellationToken.None;
        var id = Guid.NewGuid();
        await harness.Board.CreateItemAsync(BoardSection.Daily, "Read", id, ct);
        harness.Status.SetPaused(true);

        var map = await harness.Board.GetStreakMapAsync(ct);

        harness.Server.HitCount.Should().Be(0);
        map.Should().ContainKey(id);
    }

    [Fact]
    public async Task SettingsSaveAndRead_WhenPaused_MakeNoNetworkCalls()
    {
        var handler = new CountingHandler();
        var store = new StubSettingsStore(new Dictionary<string, string>
        {
            [BoardSyncPausePreference.ModeStoreKey] = "paused"
        });
        var settings = new TestSettingsService(
            new StubSettingsHttpFactory(handler),
            new FakeSession(),
            store,
            NullLogger<TestSettingsService>.Instance);

        await settings.SaveAsync(new UserPreferences(), CancellationToken.None);
        _ = await settings.GetAsync(CancellationToken.None);

        handler.HitCount.Should().Be(0);
        settings.HasPending().Should().BeTrue();
    }

    [Fact]
    public async Task SettingsSave_ReturnsBeforeTheServerWrite_AndAppliesTheChangeImmediately()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new AsyncSettingsHandler(async (_, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var store = new StubSettingsStore([]);
        var settings = new TestSettingsService(
            new StubSettingsHttpFactory(handler),
            new FakeSession(),
            store,
            NullLogger<TestSettingsService>.Instance);
        var changed = 0;
        settings.Changed += (_, _) => changed++;

        var saveTask = settings.SaveAsync(new UserPreferences(), CancellationToken.None);
        await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        saveTask.IsCompleted.Should().BeTrue("the caller must not wait for the server write");
        changed.Should().Be(1);
        settings.HasPending().Should().BeTrue();

        gate.SetResult();
        for (var i = 0; i < 50 && settings.HasPending(); i++)
        {
            await Task.Delay(20);
        }

        settings.HasPending().Should().BeFalse();
    }

    [Fact]
    public async Task SettingsRead_SkipsTheRemoteFetchWhileALocalSaveIsPending()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var getCount = 0;
        var handler = new AsyncSettingsHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref getCount);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new UserPreferences { DisplayName = "Stale remote" }, JsonDefaults.Api),
                        Encoding.UTF8,
                        "application/json")
                };
            }

            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var store = new StubSettingsStore([]);
        var settings = new TestSettingsService(
            new StubSettingsHttpFactory(handler),
            new FakeSession(),
            store,
            NullLogger<TestSettingsService>.Instance);
        var local = new UserPreferences { DisplayName = "Local" };

        var saveTask = settings.SaveAsync(local, CancellationToken.None);
        await handler.RequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        saveTask.IsCompleted.Should().BeTrue();

        var read = await settings.GetAsync(CancellationToken.None);

        read.DisplayName.Should().Be("Local");
        Volatile.Read(ref getCount).Should().Be(0);

        gate.SetResult();
    }

    [Fact]
    public async Task ActivityLog_WhenPaused_QueuesLocallyWithoutNetwork()
    {
        var handler = new CountingHandler();
        var store = new StubSettingsStore(new Dictionary<string, string>
        {
            [BoardSyncPausePreference.ModeStoreKey] = "paused"
        });
        using var service = new RemoteUserActivityLogService(
            new StubSettingsHttpFactory(handler),
            statsReader: null,
            eventStore: null,
            localStore: store,
            clock: null);

        await service.LogTimerSessionAsync(TimeSpan.FromMinutes(5), null, "focus", CancellationToken.None);

        handler.HitCount.Should().Be(0);
        (await service.GetPendingCountAsync(CancellationToken.None)).Should().Be(1);
    }

    [Fact]
    public async Task StatsOverview_WhenSignInExpired_ThrowsSignInRequired()
    {
        var handler = new CountingServer
        {
            Responder = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        };
        var remote = new RemoteActivityStatisticsReader(new StubSettingsHttpFactory(handler), new StubSettingsStore([]));

        var act = () => remote.GetOverviewAsync(null, null);

        await act.Should().ThrowAsync<SignInRequiredException>();
    }

    [Fact]
    public async Task StatsOverview_WhenPaused_BuildsLocallyWithoutNetwork()
    {
        using var fixture = await CreateStatsFixtureAsync("Read", pausedPreference: true);
        var ct = CancellationToken.None;
        var expected = await fixture.Offline.BuildOverviewAsync(null, null, ct);
        fixture.Handler.Responder = _ => JsonResponse(HttpStatusCode.OK, expected);

        var actual = await fixture.Reader.GetOverviewAsync(null, null, ct);

        fixture.Handler.HitCount.Should().Be(0);
        JsonSerializer.Serialize(actual, JsonDefaults.Api).Should().Be(JsonSerializer.Serialize(expected, JsonDefaults.Api));
    }

    [Fact]
    public async Task StatsOverview_WhenUnpaused_ReadsFromServer()
    {
        using var fixture = await CreateStatsFixtureAsync("Read");
        var ct = CancellationToken.None;
        var expected = await fixture.Offline.BuildOverviewAsync(null, null, ct);
        fixture.Handler.Responder = _ => JsonResponse(HttpStatusCode.OK, expected);

        var actual = await fixture.Reader.GetOverviewAsync(null, null, ct);

        fixture.Handler.HitCount.Should().Be(1);
        JsonSerializer.Serialize(actual, JsonDefaults.Api).Should().Be(JsonSerializer.Serialize(expected, JsonDefaults.Api));
    }

    [Fact]
    public async Task StatsDayDetail_WhenPaused_BuildsLocallyWithoutNetwork()
    {
        using var fixture = await CreateStatsFixtureAsync(pausedPreference: true);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var detail = await fixture.Reader.GetActivityDayDetailAsync(today, null, CancellationToken.None);

        fixture.Handler.HitCount.Should().Be(0);
        detail.Should().NotBeNull();
    }

    [Fact]
    public async Task StatsOverview_WhenOffline_BuildsLocallyWithoutNetwork()
    {
        using var fixture = await CreateStatsFixtureAsync("Meditate", status => status.UpdateOffline(true));
        var ct = CancellationToken.None;
        var expected = await fixture.Offline.BuildOverviewAsync(null, null, ct);
        fixture.Handler.Responder = _ => JsonResponse(HttpStatusCode.OK, expected);

        var actual = await fixture.Reader.GetOverviewAsync(null, null, ct);

        fixture.Handler.HitCount.Should().Be(0);
        actual.Should().NotBeNull();
    }

    [Fact]
    public async Task StatsOverview_WhenRemoteFails_GracefullyFallsBackToOffline()
    {
        using var fixture = await CreateStatsFixtureAsync("Yoga");
        fixture.Handler.Responder = _ => throw new HttpRequestException("Simulated connection failure");

        var actual = await fixture.Reader.GetOverviewAsync(null, null, CancellationToken.None);

        fixture.Handler.HitCount.Should().Be(1);
        actual.Should().NotBeNull();
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, JsonDefaults.Api), Encoding.UTF8, "application/json")
        };

    private static async Task<StatsFixture> CreateStatsFixtureAsync(
        string? dailyTitle = null,
        Action<BoardSyncStatus>? configureStatus = null,
        bool pausedPreference = false)
    {
        var handler = new CountingServer();
        var harness = new Harness();
        if (dailyTitle is not null)
        {
            await harness.Board.CreateItemAsync(BoardSection.Daily, dailyTitle, Guid.NewGuid(), CancellationToken.None);
            await harness.Board.GetSnapshotAsync(CancellationToken.None);
        }

        var services = new ServiceCollection();
        services.AddSingleton<IBoardReadService>(harness.Board);
        var offline = new OfflineActivityStatisticsProvider(
            services.BuildServiceProvider(),
            new FakeEventStore(),
            NullLogger<OfflineActivityStatisticsProvider>.Instance);
        var remote = new RemoteActivityStatisticsReader(new StubSettingsHttpFactory(handler), new StubSettingsStore([]));
        var store = pausedPreference
            ? new StubSettingsStore(new Dictionary<string, string>
            {
                [BoardSyncPausePreference.ModeStoreKey] = "paused"
            })
            : new StubSettingsStore([]);
        BoardSyncStatus? status = null;
        if (configureStatus is not null)
        {
            status = new BoardSyncStatus();
            configureStatus(status);
        }

        var reader = new PauseAwareActivityStatisticsReader(remote, offline, store, status);
        return new StatsFixture(handler, offline, reader);
    }

    private sealed class StatsFixture(
        CountingServer handler,
        OfflineActivityStatisticsProvider offline,
        PauseAwareActivityStatisticsReader reader) : IDisposable
    {
        public CountingServer Handler { get; } = handler;

        public OfflineActivityStatisticsProvider Offline { get; } = offline;

        public PauseAwareActivityStatisticsReader Reader { get; } = reader;

        public void Dispose() => Offline.Dispose();
    }

    private sealed class Harness
    {
        public const string UserKey = "PAUSETEST@LOCAL";

        public Harness()
        {
            Server = new CountingServer();
            Store = new InMemoryBoardLocalStore();
            Status = new BoardSyncStatus();
            var remote = new RemoteBoardDataService(new StubSettingsHttpFactory(Server));
            Board = new LocalFirstBoardDataService(
                Store,
                new FakeUserKeys(),
                remote,
                new FakeServices(),
                new TestUserDayService(),
                Status,
                NullLogger<LocalFirstBoardDataService>.Instance);
            Coordinator = new BoardSyncCoordinator(
                Board,
                new FakeUserKeys(),
                Status,
                new BoardSyncPausePreference(Status, new StubSettingsStore([])),
                InitialLoad,
                new RemoteBoardRefreshService(),
                NullLogger<BoardSyncCoordinator>.Instance,
                new FakeServices());
        }

        public BoardInitialLoadSignal InitialLoad { get; } = new();

        public CountingServer Server { get; }

        public InMemoryBoardLocalStore Store { get; }

        public BoardSyncStatus Status { get; }

        public LocalFirstBoardDataService Board { get; }

        public BoardSyncCoordinator Coordinator { get; }
    }

    private sealed class CountingServer : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        public int HitCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HitCount++;
            return Task.FromResult(Responder(request));
        }
    }

    private sealed class FakeUserKeys : ICurrentUserKeyProvider
    {
        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(Harness.UserKey);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeServices : IServiceProvider
    {
        private readonly FakePreferences _prefs = new();

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IUserPreferencesService) ? _prefs : null;
    }

    private sealed class FakePreferences : IUserPreferencesService
    {
        public event EventHandler? Changed;

        public Task<UserPreferences> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UserPreferences());

        public Task SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class StubSettingsStore(Dictionary<string, string> values) : ILocalSettingsStore
    {
        public Dictionary<string, string> Values { get; } = values;

        public string? Read(string key, string? defaultValue = null) =>
            Values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => Values[key] = value;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int HitCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HitCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class StubSettingsHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("https://test.local/") };
    }

    private sealed class AsyncSettingsHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        public TaskCompletionSource RequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            return responder(request, cancellationToken);
        }
    }

    private sealed class FakeSession : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public string? Email => "pause@test.local";

#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
    }

    private sealed class FakeEventStore : IActivityEventStore
    {
        public Task AppendAsync(UserActivityEventRecord record, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<UserActivityEventRecord>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserActivityEventRecord>>([]);

        public Task<IReadOnlyList<UserActivityEventRecord>> GetInRangeAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserActivityEventRecord>>([]);

        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

#pragma warning disable CS0067
        public event EventHandler<UserActivityEventRecord>? Appended;
#pragma warning restore CS0067
    }

    private sealed class TestSettingsService(
        IHttpClientFactory http,
        IClientSessionProvider session,
        ILocalSettingsStore store,
        ILogger<TestSettingsService> logger)
        : LocalFirstSettingsServiceBase<UserPreferences>(http, session, store, logger,
            new LocalFirstSettingsOptions<UserPreferences>(
                "pause_test_prefs_v1",
                "api/settings/preferences",
                UserPreferencesJson.DeserializeOrDefault,
                UserPreferencesJson.Serialize,
                SharedJson.Info<UserPreferences>()));
}
