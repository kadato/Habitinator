#pragma warning disable MUD0012

using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class HabitHeatmapDialogTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IActivityStatisticsReader _stats = Substitute.For<IActivityStatisticsReader>();
    private readonly IUserTimeZoneService _timeZoneService = Substitute.For<IUserTimeZoneService>();
    private readonly IUserDateFormatService _dateFormatService = Substitute.For<IUserDateFormatService>();
    private readonly IUserNotifier _notifier = Substitute.For<IUserNotifier>();
    private readonly IBoardDataService _boardData = Substitute.For<IBoardDataService>();

    public HabitHeatmapDialogTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<IBoardSyncStatus>(new NoOpBoardSyncStatus());
        _ctx.Services.AddSingleton(_stats);
        _ctx.Services.AddSingleton(_timeZoneService);
        _ctx.Services.AddSingleton(_dateFormatService);
        _ctx.Services.AddSingleton<IUserNotifier>(_notifier);
        _ctx.Services.AddSingleton(_boardData);
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());

        _timeZoneService.LocalToday.Returns(new DateOnly(2026, 11, 29));
        _dateFormatService.DateFormat.Returns("yyyy-MM-dd");
        _dateFormatService.Format(Arg.Any<DateOnly>())
            .Returns(x => ((DateOnly)x[0]!).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        _ctx.Render<MudPopoverProvider>();
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public async Task Renders_streaks_goals_and_the_heatmap()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        SetGraph(BuildDto(itemId, today, "r370", targetCount: 2, resetPeriod: HabitResetPeriod.Weekly));

        var provider = await OpenAsync(itemId, "Meditate", HabitResetPeriod.Weekly, 2);

        provider.Markup.Should().Contain("Meditate");
        provider.Markup.Should().Contain("Goal 2/week");
        provider.FindAll(".habit-detail-stat").Should().HaveCount(4);
        provider.Markup.Should().Contain("Current streak");
        provider.Find(".habit-detail-streaks").GetAttribute("aria-label")
            .Should().Be("Current streak 7, previous 2, longest 9 weeks. Goals met 7 of 9 weeks.");
        provider.Markup.Should().Contain(">7<");
        provider.Markup.Should().Contain(">9<");
        provider.Markup.Should().Contain("at least 2 logs");
        provider.FindAll(".stats-heatmap-day-btn").Should().NotBeEmpty();
        provider.FindAll(".hab-heatmap-legend__cell").Should().HaveCount(5);
    }

    [Fact]
    public async Task Shows_the_habit_weekday_schedule()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);
        SetGraph(BuildDto(itemId, today, "r370", weekdays: mask));

        var provider = await OpenAsync(itemId, "Meditate");

        provider.Find(".habit-detail-schedule").TextContent.Trim().Should().Be("Mon, Wed, Fri");
        provider.Markup.Should().Contain("Only scheduled days (Mon, Wed, Fri) count.");
    }

    [Fact]
    public async Task Hides_periods_without_habit_history()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        SetGraph(BuildDto(itemId, today, "r370", availablePeriodKeys: ["r370", "y2026"]));

        var provider = await OpenAsync(itemId, "Meditate");

        provider.Markup.Should().Contain("2026");
        provider.Markup.Should().NotContain("2025");
    }

    [Fact]
    public async Task Switching_period_reloads_the_habit_view()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        SetGraph(BuildDto(itemId, today, "r370"));
        _stats.GetHabitContributionsAsync("y2026", Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(BuildDto(itemId, today, "y2026")));

        var provider = await OpenAsync(itemId, "Meditate");
        var yearTab = provider.FindAll(".stats-segment__btn").Single(b => b.TextContent.Trim() == "2026");

        await provider.InvokeAsync(() => yearTab.Click());

        await provider.WaitForAssertionAsync(
            () => _ = _stats.Received(1).GetHabitContributionsAsync("y2026", Arg.Any<string?>(), Arg.Any<CancellationToken>()),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Empty_history_shows_the_empty_state()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        _stats.GetHabitContributionsAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new HabitContributionsViewDto(
                "r370",
                [new("r370", "Last 370 days")],
                [],
                today.AddDays(-30),
                today)));

        var provider = await OpenAsync(itemId, "Meditate");

        provider.Markup.Should().Contain("Nothing yet");
        provider.Markup.Should().Contain("Log this habit to begin.");
    }

    [Fact]
    public async Task A_load_failure_offers_a_retry()
    {
        var itemId = Guid.NewGuid();
        _stats.GetHabitContributionsAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<HabitContributionsViewDto>(new InvalidOperationException("boom")));

        var provider = await OpenAsync(itemId, "Meditate");

        await provider.WaitForAssertionAsync(
            () => provider.Markup.Should().Contain("Couldn't load"),
            TimeSpan.FromSeconds(5));
        provider.FindAll("button").Any(b => b.TextContent.Contains("Retry", StringComparison.Ordinal)).Should().BeTrue();
    }

    [Fact]
    public async Task A_heatmap_day_opens_the_day_detail()
    {
        var itemId = Guid.NewGuid();
        var today = new DateOnly(2026, 11, 29);
        SetGraph(BuildDto(itemId, today, "r370"));
        _stats.GetActivityDayDetailAsync(today, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ActivityDayDetailDto(today, [], 0)));

        var provider = await OpenAsync(itemId, "Meditate");
        var cell = provider.Find(".stats-heatmap-day-btn");

        await provider.InvokeAsync(() => cell.Click());

        await provider.WaitForAssertionAsync(
            () => provider.Markup.Should().Contain("Day details"),
            TimeSpan.FromSeconds(5));
    }

    private void SetGraph(HabitContributionsViewDto dto)
    {
        _stats.GetHabitContributionsAsync(Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(dto));
    }

    private static HabitContributionsViewDto BuildDto(
        Guid itemId,
        DateOnly today,
        string periodKey,
        int? targetCount = null,
        HabitResetPeriod resetPeriod = HabitResetPeriod.Daily,
        IReadOnlyList<string>? availablePeriodKeys = null,
        int weekdays = 0)
    {
        var cells = new List<ActivityHeatmapCellDto>
        {
            new(0, 0, today, 3, 3, true)
        };
        var graph = new HabitContributionGraphDto(
            itemId,
            "Meditate",
            cells,
            GridWeekColumns: 1,
            ActiveDayCount: 1,
            PeriodDayCount: 30,
            MaxDayCountInRange: 3,
            targetCount,
            resetPeriod,
            CurrentStreak: 7,
            PreviousStreak: 2,
            LongestStreak: 9,
            PeriodsMet: 7,
            PeriodsElapsed: 9,
            AvailablePeriodKeys: availablePeriodKeys ?? ["r370", "y2026"],
            Weekdays: weekdays);
        return new HabitContributionsViewDto(
            periodKey,
            [new("r370", "Last 370 days"), new("y2026", "2026"), new("y2025", "2025")],
            [graph],
            today.AddDays(-30),
            today);
    }

    private async Task<IRenderedComponent<MudDialogProvider>> OpenAsync(
        Guid itemId,
        string title,
        HabitResetPeriod resetPeriod = HabitResetPeriod.Daily,
        int? targetCount = null)
    {
        var provider = _ctx.Render<MudDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<HabitHeatmapDialog>
        {
            { x => x.BoardItemId, itemId },
            { x => x.Title, title },
            { x => x.ResetPeriod, resetPeriod },
            { x => x.TargetCount, targetCount }
        };

        await provider.InvokeAsync(async () => await dialogService.ShowAsync<HabitHeatmapDialog>(string.Empty, parameters));
        await provider.WaitForStateAsync(
            () => provider.Markup.Contains("Current streak") || provider.Markup.Contains("Nothing yet") || provider.Markup.Contains("Couldn't load"),
            TimeSpan.FromSeconds(5));
        return provider;
    }
}
