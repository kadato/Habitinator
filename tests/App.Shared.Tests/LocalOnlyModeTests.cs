using System.Net;
using System.Text;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

public sealed class LocalOnlyModeTests
{
    [Theory]
    [InlineData("local@habitinator.local", true)]
    [InlineData(" LOCAL@HABITINATOR.LOCAL ", true)]
    [InlineData("user@example.com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsLocalOnlyEmail_matches_reserved_identity_only(string? email, bool expected)
    {
        LocalOnlyMode.IsLocalOnlyEmail(email).Should().Be(expected);
    }

    [Fact]
    public async Task Board_mutations_in_local_only_mode_persist_without_outbox_or_network_calls()
    {
        var server = new CountingHandler();
        var store = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var users = new LocalOnlyUserKeyProvider();
        var remote = new RemoteBoardDataService(new StubHttpFactory(server));
        var board = new LocalFirstBoardDataService(
            store,
            users,
            remote,
            new EmptyServices(),
            new TestUserDayService(),
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);

        var id = Guid.NewGuid();
        var created = await board.CreateItemAsync(BoardSection.Habit, "Drink water", id);
        await board.RenameItemAsync(BoardSection.Habit, id, "Drink 2L water");
        var snapshot = await board.GetSnapshotAsync();

        created.Id.Should().Be(id);
        snapshot.Habits.Should().ContainSingle().Which.Title.Should().Be("Drink 2L water");
        (await store.ListOutboxAsync(LocalOnlyMode.UserKey)).Should().BeEmpty(
            "local-only mode must not accumulate outbox rows that will never sync");
        server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task SyncCoordinator_in_local_only_mode_makes_no_network_calls_and_sets_no_problem()
    {
        var server = new CountingHandler();
        var store = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var users = new LocalOnlyUserKeyProvider();
        var remote = new RemoteBoardDataService(new StubHttpFactory(server));
        var board = new LocalFirstBoardDataService(
            store,
            users,
            remote,
            new EmptyServices(),
            new TestUserDayService(),
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);
        using var coordinator = new BoardSyncCoordinator(
            board,
            users,
            status,
            new BoardSyncPausePreference(status, new StubSettingsStore([])),
            new BoardInitialLoadSignal(),
            new RemoteBoardRefreshService(),
            NullLogger<BoardSyncCoordinator>.Instance,
            new EmptyServices());

        await coordinator.RunPullAndDrainAsync(notifyOnProgress: true, CancellationToken.None);
        await coordinator.SyncNowAsync(CancellationToken.None);

        server.HitCount.Should().Be(0);
        status.SyncProblemMessage.Should().BeNull();
    }

    [Fact]
    public async Task Settings_save_and_read_in_local_only_mode_skip_network_and_pending_queue()
    {
        var server = new CountingHandler();
        var settingsStore = new StubSettingsStore([]);
        var session = new LocalOnlySession();
        var prefs = new TestSettingsService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<TestSettingsService>.Instance);
        var changed = 0;
        prefs.Changed += (_, _) => changed++;

        await prefs.SaveAsync(new UserPreferences { DisplayName = "Local Hero" });
        var loaded = await prefs.GetAsync();

        loaded.DisplayName.Should().Be("Local Hero");
        changed.Should().Be(1);
        prefs.HasPending().Should().BeFalse();
        server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task Activity_log_and_stats_in_local_only_mode_stay_completely_local()
    {
        var server = new CountingHandler();
        var settingsStore = new StubSettingsStore([]);
        var users = new LocalOnlyUserKeyProvider();
        var session = new LocalOnlySession();
        using var eventStore = new LocalActivityEventStore(services: null);
        using var activityLog = new RemoteUserActivityLogService(
            new StubHttpFactory(server),
            eventStore: eventStore,
            localStore: settingsStore,
            users: users);

        await activityLog.LogActivityAsync(ActivityEventType.HabitPlus, Guid.NewGuid(), itemTitleSnapshot: "Stretch");

        (await eventStore.GetAllAsync()).Should().ContainSingle();
        (await activityLog.GetPendingCountAsync()).Should().Be(0);
        server.HitCount.Should().Be(0);

        var boardStore = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var board = new LocalFirstBoardDataService(
            boardStore,
            users,
            new RemoteBoardDataService(new StubHttpFactory(server)),
            new EmptyServices(),
            new TestUserDayService(),
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);
        var provider = new ServiceCollection()
            .AddSingleton<IBoardReadService>(board)
            .BuildServiceProvider();
        using var offlineStats = new OfflineActivityStatisticsProvider(
            provider,
            eventStore,
            NullLogger<OfflineActivityStatisticsProvider>.Instance);
        var remoteStats = new RemoteActivityStatisticsReader(new StubHttpFactory(server), settingsStore);
        var statsReader = new PauseAwareActivityStatisticsReader(remoteStats, offlineStats, settingsStore, status, session);

        var overview = await statsReader.GetOverviewAsync(null, null);

        overview.Should().NotBeNull();
        server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task LocalUserDataImportService_restores_exported_backup_into_local_stores()
    {
        var server = new CountingHandler();
        var boardStore = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var users = new LocalOnlyUserKeyProvider();
        var session = new LocalOnlySession();
        var settingsStore = new StubSettingsStore([]);
        var userDay = new TestUserDayService();
        var board = new LocalFirstBoardDataService(
            boardStore,
            users,
            new RemoteBoardDataService(new StubHttpFactory(server)),
            new EmptyServices(),
            userDay,
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);
        using var eventStore = new LocalActivityEventStore(services: null);
        var prefs = new LocalFirstUserPreferencesService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<LocalFirstUserPreferencesService>.Instance);
        var notifications = new RemoteNotificationSettingsService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<RemoteNotificationSettingsService>.Instance);

        var habitId = Guid.NewGuid();
        await board.CreateItemAsync(BoardSection.Habit, "Meditate", habitId);
        await eventStore.AppendAsync(new UserActivityEventRecord(
            DateTimeOffset.UtcNow,
            ActivityEventType.HabitPlus,
            habitId,
            null,
            "Meditate"));
        await prefs.SaveAsync(new UserPreferences { DisplayName = "Karoly" });
        await notifications.SaveAsync(new NotificationSettings { DailyReminderEnabled = false });

        var exporter = new LocalUserDataExportService(board, eventStore, prefs, notifications, userDay);
        var exported = await exporter.ExportAsync();
        var json = SharedJson.Serialize(exported);

        // Wipe local state before restoring.
        await board.ClearAllLocalStateAsync();
        await eventStore.ClearAsync();
        await prefs.SaveAsync(new UserPreferences { DisplayName = "Reset" });

        var importer = new LocalUserDataImportService(
            boardStore,
            users,
            board,
            eventStore,
            prefs,
            notifications,
            new RemoteBoardRefreshService());

        var result = await importer.ImportAsync(json);

        result.Items.Should().Be(1);
        result.Events.Should().Be(1);
        (await board.GetSnapshotAsync()).Habits.Should().ContainSingle().Which.Title.Should().Be("Meditate");
        (await eventStore.GetAllAsync()).Should().ContainSingle();
        (await prefs.GetAsync()).DisplayName.Should().Be("Karoly");
        (await notifications.GetAsync()).DailyReminderEnabled.Should().BeFalse();
        server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task LocalUserDataImportService_rejects_invalid_json_without_wiping_existing_items()
    {
        var server = new CountingHandler();
        var boardStore = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var users = new LocalOnlyUserKeyProvider();
        var session = new LocalOnlySession();
        var settingsStore = new StubSettingsStore([]);
        var board = new LocalFirstBoardDataService(
            boardStore,
            users,
            new RemoteBoardDataService(new StubHttpFactory(server)),
            new EmptyServices(),
            new TestUserDayService(),
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);
        using var eventStore = new LocalActivityEventStore(services: null);
        var prefs = new LocalFirstUserPreferencesService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<LocalFirstUserPreferencesService>.Instance);
        var notifications = new RemoteNotificationSettingsService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<RemoteNotificationSettingsService>.Instance);

        await board.CreateItemAsync(BoardSection.Todo, "Keep me");

        var importer = new LocalUserDataImportService(
            boardStore,
            users,
            board,
            eventStore,
            prefs,
            notifications,
            new RemoteBoardRefreshService());

        Func<Task> act = () => importer.ImportAsync("{ not valid json");

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await board.GetSnapshotAsync()).Todos.Should().ContainSingle().Which.Title.Should().Be("Keep me");
    }

    [Fact]
    public async Task RemoteExportAndImportServices_delegate_locally_in_local_only_mode()
    {
        var server = new CountingHandler();
        var boardStore = new InMemoryBoardLocalStore();
        var status = new BoardSyncStatus();
        var users = new LocalOnlyUserKeyProvider();
        var session = new LocalOnlySession();
        var settingsStore = new StubSettingsStore([]);
        var userDay = new TestUserDayService();
        var board = new LocalFirstBoardDataService(
            boardStore,
            users,
            new RemoteBoardDataService(new StubHttpFactory(server)),
            new EmptyServices(),
            userDay,
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);
        using var eventStore = new LocalActivityEventStore(services: null);
        var prefs = new LocalFirstUserPreferencesService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<LocalFirstUserPreferencesService>.Instance);
        var notifications = new RemoteNotificationSettingsService(
            new StubHttpFactory(server),
            session,
            settingsStore,
            NullLogger<RemoteNotificationSettingsService>.Instance);
        var localExport = new LocalUserDataExportService(board, eventStore, prefs, notifications, userDay);
        var localImport = new LocalUserDataImportService(
            boardStore,
            users,
            board,
            eventStore,
            prefs,
            notifications,
            new RemoteBoardRefreshService());
        using var services = new ServiceCollection()
            .AddSingleton(localExport)
            .BuildServiceProvider();

        await board.CreateItemAsync(BoardSection.Daily, "Walk");
        var remoteExport = new RemoteUserDataExportService(new StubHttpFactory(server), settingsStore, session, services);
        var remoteImport = new RemoteUserDataImportService(
            new StubHttpFactory(server),
            board,
            new NoOpBoardSyncRequestor(),
            settingsStore,
            session,
            localImport);

        var exported = await remoteExport.ExportAsync();
        await board.ClearAllLocalStateAsync();
        var importResult = await remoteImport.ImportAsync(SharedJson.Serialize(exported));

        exported.Items.Should().ContainSingle();
        importResult.Items.Should().Be(1);
        (await board.GetSnapshotAsync()).Dailies.Should().ContainSingle().Which.Title.Should().Be("Walk");
        server.HitCount.Should().Be(0);
    }

    private sealed class LocalOnlyUserKeyProvider : ICurrentUserKeyProvider
    {
        public bool IsLocalOnly => true;

        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(LocalOnlyMode.UserKey);

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class LocalOnlySession : IClientSessionProvider
    {
        public bool IsLoggedIn => true;

        public bool IsLocalOnly => true;

        public string? Email => LocalOnlyMode.Email;

#pragma warning disable CS0067
        public event EventHandler? Changed;
#pragma warning restore CS0067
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

    private sealed class StubHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler) { BaseAddress = new Uri("https://test.local/") };
    }

    private sealed class StubSettingsStore(Dictionary<string, string> values) : ILocalSettingsStore
    {
        public Dictionary<string, string> Values { get; } = values;

        public string? Read(string key, string? defaultValue = null) =>
            Values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => Values[key] = value;
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class TestSettingsService(
        IHttpClientFactory http,
        IClientSessionProvider session,
        ILocalSettingsStore store,
        ILogger<TestSettingsService> logger)
        : LocalFirstSettingsServiceBase<UserPreferences>(http, session, store, logger,
            new LocalFirstSettingsOptions<UserPreferences>(
                "local_only_prefs_v1",
                "api/settings/preferences",
                UserPreferencesJson.DeserializeOrDefault,
                UserPreferencesJson.Serialize,
                SharedJson.Info<UserPreferences>()));
}
