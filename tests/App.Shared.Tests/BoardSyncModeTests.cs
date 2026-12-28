using System.Net;
using System.Text;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

namespace App.Shared.Tests;

public sealed class BoardSyncModeTests
{
    [Fact]
    public void IdleSyncInterval_is_at_least_30_minutes_to_allow_neon_scale_to_zero()
    {
        BoardSyncCoordinator.IdleSyncInterval.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public void SyncMode_defaults_to_automatic_and_reads_persisted_mode()
    {
        var emptyStore = new StubSettingsStore([]);
        BoardSyncPausePreference.GetModeIn(emptyStore).Should().Be(BoardSyncMode.Automatic);

        var pausedStore = new StubSettingsStore(new Dictionary<string, string>
        {
            [BoardSyncPausePreference.ModeStoreKey] = "paused"
        });
        BoardSyncPausePreference.GetModeIn(pausedStore).Should().Be(BoardSyncMode.Paused);

        var status = new BoardSyncStatus();
        var pref = new BoardSyncPausePreference(status, pausedStore);
        pref.Mode.Should().Be(BoardSyncMode.Paused);
        pref.IsPaused.Should().BeTrue();
        pref.AllowsLiveHub.Should().BeFalse();
    }

    [Fact]
    public void SetMode_persists_mode_updates_paused_and_controls_live_hub()
    {
        var store = new StubSettingsStore([]);
        var status = new BoardSyncStatus();
        var pref = new BoardSyncPausePreference(status, store);
        var seenModes = new List<BoardSyncMode>();
        pref.ModeChanged += (_, m) => seenModes.Add(m);

        pref.SetMode(BoardSyncMode.OnDemand);
        pref.Mode.Should().Be(BoardSyncMode.OnDemand);
        pref.IsPaused.Should().BeFalse();
        pref.AllowsLiveHub.Should().BeFalse();
        BoardSyncPausePreference.GetModeIn(store).Should().Be(BoardSyncMode.OnDemand);

        pref.SetMode(BoardSyncMode.Paused);
        pref.Mode.Should().Be(BoardSyncMode.Paused);
        pref.IsPaused.Should().BeTrue();
        pref.AllowsLiveHub.Should().BeFalse();
        store.Values[BoardSyncPausePreference.ModeStoreKey].Should().Be("paused");

        pref.SetMode(BoardSyncMode.Automatic);
        pref.Mode.Should().Be(BoardSyncMode.Automatic);
        pref.IsPaused.Should().BeFalse();
        pref.AllowsLiveHub.Should().BeTrue();
        store.Values[BoardSyncPausePreference.ModeStoreKey].Should().Be("automatic");

        seenModes.Should().Equal(BoardSyncMode.OnDemand, BoardSyncMode.Paused, BoardSyncMode.Automatic);
    }

    [Fact]
    public void OnDemand_mode_disables_idle_timer_polling_when_nothing_is_pending()
    {
        var store = new StubSettingsStore([]);
        var status = new BoardSyncStatus();
        var pref = new BoardSyncPausePreference(status, store);
        pref.SetMode(BoardSyncMode.OnDemand);

        using var coordinator = CreateCoordinator(status, pref, new CountingServer());

        coordinator.ComputeNextSyncDelay().Should().Be(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public async Task OnDemand_mode_coalesces_burst_of_debounced_edit_requests()
    {
        var server = new CountingServer
        {
            Responder = request =>
            {
                var path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("board/sync", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            JsonSerializer.Serialize(new BoardSyncDelta([], [], DateTimeOffset.UtcNow.ToString("O")), JsonDefaults.Api),
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                var now = DateTimeOffset.UtcNow;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(
                            new BoardSnapshot(
                                [],
                                [],
                                [new TodoItem { Id = Guid.NewGuid(), Title = "Existing", CreatedAtUtc = now, ServerUpdatedAtUtc = now, SortOrder = 1 }]),
                            JsonDefaults.Api),
                        Encoding.UTF8,
                        "application/json")
                };
            }
        };
        var store = new StubSettingsStore([]);
        var status = new BoardSyncStatus();
        var pref = new BoardSyncPausePreference(status, store);
        pref.SetMode(BoardSyncMode.OnDemand);
        var initialLoad = new BoardInitialLoadSignal();
        initialLoad.MarkComplete();
        var debounce = TimeSpan.FromMilliseconds(200);

        using var coordinator = CreateCoordinator(
            status,
            pref,
            server,
            initialLoad,
            onDemandEditDebounce: debounce);
        coordinator.Start();

        // Wait for the initial pull on open to finish.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && (status.LastSyncedUtc is null || status.IsSyncing))
        {
            await Task.Delay(20);
        }

        status.LastSyncedUtc.Should().NotBeNull();
        status.IsSyncing.Should().BeFalse();
        var baselineHits = server.HitCount;
        baselineHits.Should().BeGreaterThan(0);

        // Fire a burst of 5 edit-triggered debounced sync requests. Queue them without
        // yielding so scheduler jitter cannot stretch the burst past the debounce window.
        for (var i = 0; i < 5; i++)
        {
            coordinator.RequestDebouncedSync();
        }

        // Wait for the single coalesced sync pass to start.
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && server.HitCount == baselineHits)
        {
            await Task.Delay(20);
        }

        server.HitCount.Should().BeGreaterThan(baselineHits, "the debounced burst must sync");

        // Give any uncoalesced requests time to run their own debounce windows.
        await Task.Delay(debounce * 5);

        (server.HitCount - baselineHits).Should().Be(1,
            "rapid edits in OnDemand mode must coalesce into a single sync pass");
    }

    [Fact]
    public async Task VisibilityBridge_raises_visibility_changed_for_hub_lifecycle()
    {
        var events = new List<bool>();
        var bridge = new BoardRemoteNotifyBridge(new RemoteBoardRefreshService(), new EmptyServices());
        bridge.VisibilityChanged += (_, visible) => events.Add(visible);

        bridge.OnBecameHidden();
        await bridge.OnBecameVisible();

        events.Should().Equal(false, true);
    }

    private static BoardSyncCoordinator CreateCoordinator(
        BoardSyncStatus status,
        BoardSyncPausePreference pref,
        CountingServer server,
        BoardInitialLoadSignal? initialLoad = null,
        TimeSpan? onDemandEditDebounce = null)
    {
        var boardStore = new InMemoryBoardLocalStore();
        var remote = new RemoteBoardDataService(new StubHttpFactory(server));
        var users = new FakeUserKeys();
        var board = new LocalFirstBoardDataService(
            boardStore,
            users,
            remote,
            new EmptyServices(),
            new TestUserDayService(),
            status,
            NullLogger<LocalFirstBoardDataService>.Instance);

        return new BoardSyncCoordinator(
            board,
            users,
            status,
            pref,
            initialLoad ?? new BoardInitialLoadSignal(),
            new RemoteBoardRefreshService(),
            NullLogger<BoardSyncCoordinator>.Instance,
            new EmptyServices(),
            onDemandEditDebounce: onDemandEditDebounce);
    }

    private sealed class StubSettingsStore(Dictionary<string, string> values) : ILocalSettingsStore
    {
        public Dictionary<string, string> Values { get; } = values;

        public string? Read(string key, string? defaultValue = null) =>
            Values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => Values[key] = value;
    }

    private sealed class CountingServer : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };

        public int HitCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HitCount++;
            return Task.FromResult(Responder(request));
        }
    }

    private sealed class StubHttpFactory(CountingServer server) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(server) { BaseAddress = new Uri("https://test.local/") };
    }

    private sealed class FakeUserKeys : ICurrentUserKeyProvider
    {
        public Task<string?> GetUserKeyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("MODETEST@LOCAL");

        public Task<bool> HasAuthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
