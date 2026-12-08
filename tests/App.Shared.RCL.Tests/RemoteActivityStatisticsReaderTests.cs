using System.Net;
using System.Text.Json;

using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Remote;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class RemoteActivityStatisticsReaderTests
{
    private sealed class MockHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(handler(request));
        }
    }

    [Fact]
    public async Task GetOverviewAsync_ReturnsExpectedData_AndCachesSubsequentCall()
    {
        var overview = new ActivityOverviewDto(
            new ActivityDashboardDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                53,
                10,
                30,
                5,
                new DateOnly(2026, 8, 1),
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17),
                370,
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17),
                ["tag1"]),
            new DailyContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17)),
            new HabitContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17)));

        var json = JsonSerializer.Serialize(overview, JsonDefaults.Api);

        var handler = new MockHttpMessageHandler(req =>
        {
            req.RequestUri!.PathAndQuery.Should().Contain("/api/activity/overview");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            };
        });

        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient("api").Returns(httpClient);

        var reader = new RemoteActivityStatisticsReader(factory);

        // First call - should hit HTTP handler
        var result1 = await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        result1.Should().NotBeNull();
        result1.Dashboard.TotalEvents.Should().Be(10);
        handler.CallCount.Should().Be(1);

        // Second call with same parameters. Served from memory cache so call count stays 1.
        var result2 = await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        result2.Should().NotBeNull();
        result2.Dashboard.TotalEvents.Should().Be(10);
        handler.CallCount.Should().Be(1);

        // Invalidate cache - third call should hit HTTP handler again
        reader.InvalidateCache();
        var result3 = await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        result3.Should().NotBeNull();
        handler.CallCount.Should().Be(2);
    }

    [Fact]
    public async Task GetOverviewAsync_RefreshesPersistedOverviewWhenOnline()
    {
        var settings = new MemorySettingsStore();
        var firstHandler = new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 10)));
        var firstReader = new RemoteActivityStatisticsReader(Factory(firstHandler), settings);
        var first = await firstReader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        first.Dashboard.TotalEvents.Should().Be(10);
        firstHandler.CallCount.Should().Be(1);

        // A fresh app load hydrates the persisted overview for instant paint, but
        // must still fetch a fresh copy while online.
        var secondHandler = new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 99)));
        var secondReader = new RemoteActivityStatisticsReader(Factory(secondHandler), settings);
        var second = await secondReader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);

        second.Dashboard.TotalEvents.Should().Be(99);
        secondHandler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task PersistedOverview_IsScopedToTheSignedInUser()
    {
        var settings = new MemorySettingsStore();
        var aSession = new FakeSession { Email = "a@local" };
        var first = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 10)))),
            settings,
            services: new FakeServices(aSession));
        await first.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);

        settings.Read("habitinator_stats_overview_cache_v2_A@LOCAL").Should().NotBeNullOrEmpty();

        // A fresh load for another account must not paint A's persisted overview.
        var bSession = new FakeSession { Email = "b@local" };
        var second = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 99)))),
            settings,
            services: new FakeServices(bSession));
        second.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out _).Should().BeFalse();
        (await second.GetOverviewAsync(DailyGraphPeriods.Rolling370Days)).Dashboard.TotalEvents.Should().Be(99);

        // B's own cache paints instantly on the next load.
        var third = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 0)))),
            settings,
            services: new FakeServices(new FakeSession { Email = "b@local" }));
        third.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out var cached).Should().BeTrue();
        cached!.Dashboard.TotalEvents.Should().Be(99);
    }

    [Fact]
    public async Task ReconcileAsync_InvalidatesOnlyWhenTheServerCursorChanges()
    {
        var cursor = "1:100";
        var overviewCalls = 0;
        var handler = new MockHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/activity/cursor", StringComparison.Ordinal))
            {
                return JsonResponse(JsonSerializer.Serialize(
                    new ActivityStatsCursorDto(cursor, 1, DateTimeOffset.UtcNow),
                    JsonDefaults.Api));
            }

            overviewCalls++;
            return JsonResponse(OverviewJson(totalEvents: overviewCalls));
        });
        var reader = new RemoteActivityStatisticsReader(Factory(handler));

        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        overviewCalls.Should().Be(1);

        await reader.ReconcileAsync();
        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        overviewCalls.Should().Be(2, "a changed cursor drops the cache");

        await reader.ReconcileAsync();
        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        overviewCalls.Should().Be(2, "the same cursor keeps the cache");

        cursor = "2:200";
        await reader.ReconcileAsync();
        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        overviewCalls.Should().Be(3);
    }

    [Fact]
    public async Task InvalidateCache_ClearsOnlyTheActiveUsersCache()
    {
        var settings = new MemorySettingsStore();
        var a = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 10)))),
            settings,
            services: new FakeServices(new FakeSession { Email = "a@local" }));
        await a.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);

        var b = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 99)))),
            settings,
            services: new FakeServices(new FakeSession { Email = "b@local" }));
        await b.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);

        b.InvalidateCache();

        settings.Read("habitinator_stats_overview_cache_v2_B@LOCAL").Should().BeNullOrEmpty();
        settings.Read("habitinator_stats_overview_cache_v2_A@LOCAL").Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void CachedOverview_IsNotReadBeforeTheSessionEmailIsAvailable()
    {
        var settings = new MemorySettingsStore();
        settings.Write("habitinator_stats_overview_cache_v2", OverviewJson(totalEvents: 10));
        var session = new FakeSession { Email = null };
        var reader = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 0)))),
            settings,
            services: new FakeServices(session));

        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out _).Should().BeFalse();

        session.SetEmail("a@local");
        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out _).Should().BeFalse();
        settings.Read("habitinator_stats_overview_cache_v2").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task SessionChange_ClearsTheInMemoryOverview()
    {
        var session = new FakeSession { Email = "a@local" };
        var reader = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 10)))),
            new MemorySettingsStore(),
            services: new FakeServices(session));

        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out _).Should().BeTrue();

        session.SetEmail("b@local");

        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out _).Should().BeFalse();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class FakeServices(IClientSessionProvider session) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IClientSessionProvider) ? session : null;
    }

    private sealed class FakeSession : IClientSessionProvider
    {
        public bool IsLoggedIn => !string.IsNullOrEmpty(Email);

        public string? Email { get; set; }

        public event EventHandler? Changed;

        public void SetEmail(string? email)
        {
            Email = email;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string OverviewJson(int totalEvents)
    {
        var overview = new ActivityOverviewDto(
            new ActivityDashboardDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                53,
                totalEvents,
                30,
                5,
                new DateOnly(2026, 8, 1),
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17),
                370,
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17),
                []),
            new DailyContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17)),
            new HabitContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 8, 1),
                new DateOnly(2026, 8, 17)));
        return JsonSerializer.Serialize(overview, JsonDefaults.Api);
    }

    private static IHttpClientFactory Factory(MockHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient("api").Returns(httpClient);
        return factory;
    }

    [Fact]
    public void Cache_stays_bounded_when_tag_filters_accumulate()
    {
        var overview = new ActivityOverviewDto(
            new ActivityDashboardDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                53,
                0,
                0,
                0,
                null,
                new DateOnly(2025, 1, 1),
                new DateOnly(2026, 1, 1),
                370,
                new DateOnly(2025, 1, 1),
                new DateOnly(2026, 1, 1),
                []),
            new DailyContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 1, 1),
                new DateOnly(2026, 1, 1)),
            new HabitContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                new DateOnly(2025, 1, 1),
                new DateOnly(2026, 1, 1)));

        var json = JsonSerializer.Serialize(overview, JsonDefaults.Api);
        var reader = new RemoteActivityStatisticsReader(
            Substitute.For<IHttpClientFactory>(),
            new AnyKeySettingsStore(json));

        for (var i = 0; i < 220; i++)
        {
            reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, $"tag-{i}", out var cached)
                .Should().BeTrue();
            cached.Should().NotBeNull();
        }

        reader.CacheEntryCount.Should().BeLessThanOrEqualTo(120);
    }

    [Fact]
    public async Task MarkStale_KeepsCachedOverviewAvailable_WhileForcingNextReadToRefresh()
    {
        var calls = 0;
        var handler = new MockHttpMessageHandler(_ =>
        {
            calls++;
            return JsonResponse(OverviewJson(totalEvents: calls * 10));
        });
        var reader = new RemoteActivityStatisticsReader(Factory(handler), new MemorySettingsStore());

        var first = await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        first.Dashboard.TotalEvents.Should().Be(10);
        calls.Should().Be(1);

        reader.MarkStale();

        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out var stale).Should().BeTrue();
        stale!.Dashboard.TotalEvents.Should().Be(10);

        var refreshed = await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        refreshed.Dashboard.TotalEvents.Should().Be(20);
        calls.Should().Be(2);
    }

    [Fact]
    public async Task ApplyOptimisticActivity_PatchesCachedOverview_AndRevalidatesOnNextFetch()
    {
        var today = new DateOnly(2026, 8, 17);
        var habitId = Guid.NewGuid();
        var initialOverview = new ActivityOverviewDto(
            new ActivityDashboardDto(
                DailyGraphPeriods.Rolling370Days,
                [new ActivityWeekBarDto(0, today, 2, 0)],
                [new ActivityHeatmapCellDto(0, 0, today, 2, 2, true)],
                53,
                2,
                0,
                2,
                today,
                today.AddDays(-369),
                today,
                370,
                today,
                today,
                []),
            new DailyContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [],
                today.AddDays(-369),
                today),
            new HabitContributionsViewDto(
                DailyGraphPeriods.Rolling370Days,
                [],
                [
                    new HabitContributionGraphDto(
                        habitId,
                        "Hydrate",
                        [new ActivityHeatmapCellDto(0, 0, today, 0, 0, true)],
                        53,
                        0,
                        370,
                        0)
                ],
                today.AddDays(-369),
                today));
        var calls = 0;
        var handler = new MockHttpMessageHandler(_ =>
        {
            calls++;
            return JsonResponse(JsonSerializer.Serialize(initialOverview, JsonDefaults.Api));
        });
        var reader = new RemoteActivityStatisticsReader(Factory(handler), new MemorySettingsStore());

        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        calls.Should().Be(1);

        reader.ApplyOptimisticActivity(Models.ActivityEventType.HabitPlus, habitId, today);

        reader.TryGetCachedOverview(DailyGraphPeriods.Rolling370Days, null, out var optimistic).Should().BeTrue();
        optimistic!.Dashboard.TotalEvents.Should().Be(3);
        optimistic.Dashboard.Heatmap[0].Count.Should().Be(3);
        optimistic.Dashboard.WeekBars[0].EventCount.Should().Be(3);
        optimistic.HabitContributions.Graphs[0].Heatmap[0].Count.Should().Be(1);
        optimistic.HabitContributions.Graphs[0].ActiveDayCount.Should().Be(1);

        // Next fetch still reconciles with the server because optimistic patches stay stale.
        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        calls.Should().Be(2);
    }

    [Fact]
    public async Task GetOverviewAsync_DoesNotRewritePersistentStoreOnCacheHit()
    {
        var store = new CountingSettingsStore();
        var reader = new RemoteActivityStatisticsReader(
            Factory(new MockHttpMessageHandler(_ => JsonResponse(OverviewJson(totalEvents: 5)))),
            store);

        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        var writesAfterFirstFetch = store.WriteCount;
        writesAfterFirstFetch.Should().Be(1);

        await reader.GetOverviewAsync(DailyGraphPeriods.Rolling370Days);
        store.WriteCount.Should().Be(writesAfterFirstFetch, "a memory cache hit must not re-serialize to localStorage");
    }

    private sealed class CountingSettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [];
        public int WriteCount { get; private set; }

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value)
        {
            WriteCount++;
            _values[key] = value;
        }
    }

    private sealed class AnyKeySettingsStore(string value) : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _writes = [];

        public string? Read(string key, string? defaultValue = null) =>
            _writes.TryGetValue(key, out var written) ? written : value;

        public void Write(string key, string value) => _writes[key] = value;
    }

    private sealed class MemorySettingsStore : ILocalSettingsStore
    {
        private readonly Dictionary<string, string> _values = [];

        public string? Read(string key, string? defaultValue = null) =>
            _values.TryGetValue(key, out var value) ? value : defaultValue;

        public void Write(string key, string value) => _values[key] = value;
    }
}
