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
        using var h = new Harness();

        var id = Guid.NewGuid();
        var created = await h.Board.CreateItemAsync(BoardSection.Habit, "Drink water", id);
        await h.Board.RenameItemAsync(BoardSection.Habit, id, "Drink 2L water");
        var snapshot = await h.Board.GetSnapshotAsync();

        created.Id.Should().Be(id);
        snapshot.Habits.Should().ContainSingle().Which.Title.Should().Be("Drink 2L water");
        (await h.BoardStore.ListOutboxAsync(LocalOnlyMode.UserKey)).Should().BeEmpty(
            "local-only mode must not accumulate outbox rows that will never sync");
        h.Server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task SyncCoordinator_in_local_only_mode_makes_no_network_calls_and_sets_no_problem()
    {
        using var h = new Harness();
        using var coordinator = new BoardSyncCoordinator(
            h.Board,
            h.Users,
            h.Status,
            new BoardSyncPausePreference(h.Status, h.SettingsStore),
            new BoardInitialLoadSignal(),
            new RemoteBoardRefreshService(),
            NullLogger<BoardSyncCoordinator>.Instance,
            new EmptyServices());

        await coordinator.RunPullAndDrainAsync(notifyOnProgress: true, CancellationToken.None);
        await coordinator.SyncNowAsync(CancellationToken.None);

        h.Server.HitCount.Should().Be(0);
        h.Status.SyncProblemMessage.Should().BeNull();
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
        using var h = new Harness();
        using var activityLog = new RemoteUserActivityLogService(
            h.HttpFactory,
            eventStore: h.EventStore,
            localStore: h.SettingsStore,
            users: h.Users);

        await activityLog.LogActivityAsync(ActivityEventType.HabitPlus, Guid.NewGuid(), itemTitleSnapshot: "Stretch");

        (await h.EventStore.GetAllAsync()).Should().ContainSingle();
        (await activityLog.GetPendingCountAsync()).Should().Be(0);
        h.Server.HitCount.Should().Be(0);

        var provider = new ServiceCollection()
            .AddSingleton<IBoardReadService>(h.Board)
            .BuildServiceProvider();
        using var offlineStats = new OfflineActivityStatisticsProvider(
            provider,
            h.EventStore,
            NullLogger<OfflineActivityStatisticsProvider>.Instance);
        var remoteStats = new RemoteActivityStatisticsReader(h.HttpFactory, h.SettingsStore);
        var statsReader = new PauseAwareActivityStatisticsReader(remoteStats, offlineStats, h.SettingsStore, h.Status, h.Session);

        var overview = await statsReader.GetOverviewAsync(null, null);

        overview.Should().NotBeNull();
        h.Server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task LocalUserDataImportService_restores_exported_backup_into_local_stores()
    {
        using var h = new Harness();

        var habitId = Guid.NewGuid();
        await h.Board.CreateItemAsync(BoardSection.Habit, "Meditate", habitId);
        await h.EventStore.AppendAsync(new UserActivityEventRecord(
            DateTimeOffset.UtcNow,
            ActivityEventType.HabitPlus,
            habitId,
            null,
            "Meditate"));
        await h.Preferences.SaveAsync(new UserPreferences { DisplayName = "Karoly" });
        await h.Notifications.SaveAsync(new NotificationSettings { DailyReminderEnabled = false });

        var exporter = new LocalUserDataExportService(h.Board, h.EventStore, h.Preferences, h.Notifications, h.UserDay);
        var exported = await exporter.ExportAsync();
        var json = SharedJson.Serialize(exported);

        await h.Board.ClearAllLocalStateAsync();
        await h.EventStore.ClearAsync();
        await h.Preferences.SaveAsync(new UserPreferences { DisplayName = "Reset" });

        var importer = h.CreateImporter();

        var result = await importer.ImportAsync(json);

        result.Items.Should().Be(1);
        result.Events.Should().Be(1);
        (await h.Board.GetSnapshotAsync()).Habits.Should().ContainSingle().Which.Title.Should().Be("Meditate");
        (await h.EventStore.GetAllAsync()).Should().ContainSingle();
        (await h.Preferences.GetAsync()).DisplayName.Should().Be("Karoly");
        (await h.Notifications.GetAsync()).DailyReminderEnabled.Should().BeFalse();
        h.Server.HitCount.Should().Be(0);
    }

    [Fact]
    public async Task LocalUserDataImportService_rejects_invalid_json_without_wiping_existing_items()
    {
        using var h = new Harness();

        await h.Board.CreateItemAsync(BoardSection.Todo, "Keep me");

        var importer = h.CreateImporter();

        Func<Task> act = () => importer.ImportAsync("{ not valid json");

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await h.Board.GetSnapshotAsync()).Todos.Should().ContainSingle().Which.Title.Should().Be("Keep me");
    }

    [Fact]
    public async Task RemoteExportAndImportServices_delegate_locally_in_local_only_mode()
    {
        using var h = new Harness();
        var localExport = new LocalUserDataExportService(h.Board, h.EventStore, h.Preferences, h.Notifications, h.UserDay);
        var localImport = h.CreateImporter();
        using var services = new ServiceCollection()
            .AddSingleton(localExport)
            .BuildServiceProvider();

        await h.Board.CreateItemAsync(BoardSection.Daily, "Walk");
        var remoteExport = new RemoteUserDataExportService(h.HttpFactory, h.SettingsStore, h.Session, services);
        var remoteImport = new RemoteUserDataImportService(
            h.HttpFactory,
            h.Board,
            new NoOpBoardSyncRequestor(),
            h.SettingsStore,
            h.Session,
            localImport);

        var exported = await remoteExport.ExportAsync();
        await h.Board.ClearAllLocalStateAsync();
        var importResult = await remoteImport.ImportAsync(SharedJson.Serialize(exported));

        exported.Items.Should().ContainSingle();
        importResult.Items.Should().Be(1);
        (await h.Board.GetSnapshotAsync()).Dailies.Should().ContainSingle().Which.Title.Should().Be("Walk");
        h.Server.HitCount.Should().Be(0);
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            HttpFactory = new StubHttpFactory(Server);
            Board = new LocalFirstBoardDataService(
                BoardStore,
                Users,
                new RemoteBoardDataService(HttpFactory),
                new EmptyServices(),
                UserDay,
                Status,
                NullLogger<LocalFirstBoardDataService>.Instance);
            Preferences = new LocalFirstUserPreferencesService(
                HttpFactory,
                Session,
                SettingsStore,
                NullLogger<LocalFirstUserPreferencesService>.Instance);
            Notifications = new RemoteNotificationSettingsService(
                HttpFactory,
                Session,
                SettingsStore,
                NullLogger<RemoteNotificationSettingsService>.Instance);
        }

        public CountingHandler Server { get; } = new();
        public InMemoryBoardLocalStore BoardStore { get; } = new();
        public BoardSyncStatus Status { get; } = new();
        public LocalOnlyUserKeyProvider Users { get; } = new();
        public LocalOnlySession Session { get; } = new();
        public StubSettingsStore SettingsStore { get; } = new StubSettingsStore([]);
        public TestUserDayService UserDay { get; } = new();
        public StubHttpFactory HttpFactory { get; }
        public LocalFirstBoardDataService Board { get; }
        public LocalActivityEventStore EventStore { get; } = new(services: null);
        public LocalFirstUserPreferencesService Preferences { get; }
        public RemoteNotificationSettingsService Notifications { get; }

        public LocalUserDataImportService CreateImporter() => new(
            BoardStore,
            Users,
            Board,
            EventStore,
            Preferences,
            Notifications,
            new RemoteBoardRefreshService());

        public void Dispose() => EventStore.Dispose();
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
