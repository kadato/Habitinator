#pragma warning disable MUD0012

using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Board.Local;

using Bunit;
using Bunit.TestDoubles;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class StatisticsPanelTests : IAsyncDisposable
{
    private const string OverviewStateKey = "stats_overview_data";

    private readonly BunitContext _ctx = new();
    private readonly IActivityStatisticsReader _stats = Substitute.For<IActivityStatisticsReader>();
    private readonly IBoardReadService _boardData = Substitute.For<IBoardReadService>();
    private readonly IUserDateFormatService _dateFormat = Substitute.For<IUserDateFormatService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IBoardSyncStatus _syncStatus = Substitute.For<IBoardSyncStatus>();
    private readonly IActivityEventStore _eventStore = Substitute.For<IActivityEventStore>();
    private readonly BunitPersistentComponentState _persistentState;

    public StatisticsPanelTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton(_stats);
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton(_dateFormat);
        _ctx.Services.AddSingleton(_notifier);
        _ctx.Services.AddSingleton(_dialogs);
        _ctx.Services.AddSingleton(_syncStatus);
        _ctx.Services.AddSingleton(Substitute.For<IBoardSyncRequestor>());
        _ctx.Services.AddLogging();
        _ctx.Services.AddSingleton<IOfflineStatisticsProvider>(new OfflineActivityStatisticsProvider(
            _ctx.Services,
            _eventStore,
            NullLogger<OfflineActivityStatisticsProvider>.Instance));
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());
        _persistentState = _ctx.AddBunitPersistentComponentState();
        _ctx.Render<MudPopoverProvider>();

        _boardData.GetStreakMapAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Dictionary<Guid, int>>([]));
        _dateFormat.Format(Arg.Any<DateOnly>())
            .Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Loads_the_whole_dashboard_with_one_overview_call()
    {
        var overview = BuildOverview();
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(overview));

        var cut = _ctx.Render<StatisticsPanel>();

        await cut.WaitForAssertionAsync(
            () => _ = _stats.Received(1).GetOverviewAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));

        _ = _stats.DidNotReceive().GetDashboardAsync(
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        _ = _stats.DidNotReceive().GetDailyContributionsAsync(
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        _ = _stats.DidNotReceive().GetHabitContributionsAsync(
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        cut.Markup.Should().Contain("Activity heatmap");
    }

    [Fact]
    public async Task Revalidates_after_painting_the_persisted_dashboard()
    {
        var overview = BuildOverview();
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(overview));

        _persistentState.Persist(OverviewStateKey, PersistedState(overview));

        var cut = _ctx.Render<StatisticsPanel>();

        await cut.WaitForAssertionAsync(
            () => _ = _stats.Received(1).GetOverviewAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));

        cut.Markup.Should().Contain("Activity heatmap");
    }

    [Fact]
    public async Task Paints_the_persisted_dashboard_while_the_grids_load()
    {
        var overview = BuildOverview();
        var answer = new TaskCompletionSource<ActivityOverviewDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(answer.Task);

        _persistentState.Persist(OverviewStateKey, PersistedState(overview));

        var cut = _ctx.Render<StatisticsPanel>();

        cut.Markup.Should().Contain("Activity heatmap");
        cut.Markup.Should().Contain("Loading graphs");

        answer.SetResult(overview);
        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().NotContain("Loading graphs"),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Paints_the_local_event_log_before_the_server_answers()
    {
        var itemId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        _eventStore.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<UserActivityEventRecord>>(
            [
                new(DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, itemId, null, null)
            ]));
        var snapshot = new BoardSnapshot(
            [new HabitItem { Id = itemId, Title = "Local habit", CreatedAtUtc = DateTimeOffset.UtcNow }],
            [],
            []);
        _boardData.TryGetCachedSnapshot(out Arg.Any<BoardSnapshot?>())
            .Returns(call =>
            {
                call[0] = snapshot;
                return true;
            });

        var answer = new TaskCompletionSource<ActivityOverviewDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(answer.Task);

        var cut = _ctx.Render<StatisticsPanel>();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Local habit"),
            TimeSpan.FromSeconds(5));

        answer.SetResult(BuildOverviewWithHabit(Guid.NewGuid(), today));
        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Meditate"),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Uses_cached_grids_beside_the_fresh_persisted_dashboard()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var overview = BuildOverviewWithHabit(Guid.NewGuid(), today);
        var answer = new TaskCompletionSource<ActivityOverviewDto>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(answer.Task);
        _stats.TryGetCachedOverview(Arg.Any<string?>(), Arg.Any<string?>(), out Arg.Any<ActivityOverviewDto?>())
            .Returns(call =>
            {
                call[2] = overview;
                return true;
            });

        _persistentState.Persist(OverviewStateKey, PersistedState(overview));

        var cut = _ctx.Render<StatisticsPanel>();

        cut.Markup.Should().Contain("Activity heatmap");
        cut.Markup.Should().Contain("Meditate");
        cut.Markup.Should().NotContain("Loading graphs");

        answer.SetResult(overview);
        await cut.WaitForAssertionAsync(
            () => _ = _stats.Received(1).GetOverviewAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Ignores_sync_ticks_that_do_not_change_the_offline_banner()
    {
        var overview = BuildOverview();
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(overview));

        var cut = _ctx.Render<StatisticsPanel>();
        await cut.WaitForAssertionAsync(
            () => _ = _stats.Received(1).GetOverviewAsync(
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));

        var renders = cut.RenderCount;
        _syncStatus.Changed += Raise.Event<EventHandler>(_syncStatus, EventArgs.Empty);
        await cut.InvokeAsync(() => { });

        cut.RenderCount.Should().Be(renders);

        _syncStatus.IsOffline.Returns(true);
        _syncStatus.Changed += Raise.Event<EventHandler>(_syncStatus, EventArgs.Empty);
        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Offline. Showing saved stats."),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Habit_block_shows_streaks_and_opens_the_detail_dialog()
    {
        var itemId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var overview = BuildOverviewWithHabit(itemId, today);
        _stats.GetOverviewAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(overview));
        _dialogs.ShowAsync<HabitHeatmapDialog>(
                Arg.Any<string?>(),
                Arg.Any<DialogParameters<HabitHeatmapDialog>>(),
                Arg.Any<DialogOptions>())
            .Returns(Task.FromResult(Substitute.For<IDialogReference>()));

        var cut = _ctx.Render<StatisticsPanel>();

        await cut.WaitForAssertionAsync(
            () => cut.Markup.Should().Contain("Meditate"),
            TimeSpan.FromSeconds(5));

        cut.Find(".stats-habit-streak-stats").GetAttribute("aria-label")
            .Should().Contain("Current 4")
            .And.Contain("longest 9")
            .And.Contain("Goals met 6 of 8");
        cut.FindAll(".stats-habit-streak-stats .stats-daily-streak-stat__value").Select(e => e.TextContent.Trim())
            .Should().Equal("4", "2", "9");

        var title = cut.Find("button[aria-label='View streaks and heatmap for Meditate']");
        await cut.InvokeAsync(() => title.Click());

        await cut.WaitForAssertionAsync(
            () => _ = _dialogs.Received(1).ShowAsync<HabitHeatmapDialog>(
                Arg.Any<string?>(),
                Arg.Any<DialogParameters<HabitHeatmapDialog>>(),
                Arg.Any<DialogOptions>()),
            TimeSpan.FromSeconds(5));
    }

    private static StatisticsDashboardState PersistedState(ActivityOverviewDto overview)
        => new(overview.Dashboard, overview.DailyContributions.PeriodOptions);

    private static ActivityOverviewDto BuildOverviewWithHabit(Guid itemId, DateOnly today)
    {
        var dashboard = new ActivityDashboardDto(
            DailyGraphPeriods.Rolling370Days,
            WeekBars: [],
            Heatmap: [],
            GridWeekColumns: 1,
            TotalEvents: 0,
            TotalFocusMinutes: 0,
            MaxDayCount: 0,
            BusiestDay: null,
            RangeStart: today.AddDays(-1),
            RangeEnd: today,
            HeatmapDataDayCount: 1,
            WeekBarsRangeStart: today,
            WeekBarsRangeEnd: today,
            AvailableTags: []);
        var daily = new DailyContributionsViewDto(
            DailyGraphPeriods.Rolling370Days,
            [new DailyGraphPeriodOption(DailyGraphPeriods.Rolling370Days, "Last 370 days")],
            Graphs: [],
            RangeStart: today.AddDays(-1),
            RangeEnd: today);
        var habitGraph = new HabitContributionGraphDto(
            itemId,
            "Meditate",
            [new ActivityHeatmapCellDto(0, 0, today, 2, 2, true)],
            GridWeekColumns: 1,
            ActiveDayCount: 1,
            PeriodDayCount: 7,
            MaxDayCountInRange: 2,
            TargetCount: 2,
            ResetPeriod: HabitResetPeriod.Weekly,
            CurrentStreak: 4,
            PreviousStreak: 2,
            LongestStreak: 9,
            PeriodsMet: 6,
            PeriodsElapsed: 8);
        var habit = new HabitContributionsViewDto(
            DailyGraphPeriods.Rolling370Days,
            [new DailyGraphPeriodOption(DailyGraphPeriods.Rolling370Days, "Last 370 days")],
            [habitGraph],
            RangeStart: today.AddDays(-6),
            RangeEnd: today);
        return new ActivityOverviewDto(dashboard, daily, habit);
    }

    private static ActivityOverviewDto BuildOverview()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var dashboard = new ActivityDashboardDto(
            DailyGraphPeriods.Rolling370Days,
            WeekBars: [],
            Heatmap: [],
            GridWeekColumns: 1,
            TotalEvents: 0,
            TotalFocusMinutes: 0,
            MaxDayCount: 0,
            BusiestDay: null,
            RangeStart: today.AddDays(-1),
            RangeEnd: today,
            HeatmapDataDayCount: 1,
            WeekBarsRangeStart: today,
            WeekBarsRangeEnd: today,
            AvailableTags: []);
        var daily = new DailyContributionsViewDto(
            DailyGraphPeriods.Rolling370Days,
            [new DailyGraphPeriodOption(DailyGraphPeriods.Rolling370Days, "Last 370 days")],
            Graphs: [],
            RangeStart: today.AddDays(-1),
            RangeEnd: today);
        var habit = new HabitContributionsViewDto(
            DailyGraphPeriods.Rolling370Days,
            [new DailyGraphPeriodOption(DailyGraphPeriods.Rolling370Days, "Last 370 days")],
            Graphs: [],
            RangeStart: today.AddDays(-1),
            RangeEnd: today);
        return new ActivityOverviewDto(dashboard, daily, habit);
    }
}
