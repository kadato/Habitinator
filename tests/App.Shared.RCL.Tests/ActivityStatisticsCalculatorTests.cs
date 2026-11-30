using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.RCL.Tests;

public sealed class ActivityStatisticsCalculatorTests
{
    private static readonly Guid DailyId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid TodoId = Guid.Parse("22222222-2222-2222-2222-222222222202");
    private static readonly Guid HabitId = Guid.Parse("33333333-3333-3333-3333-333333333303");

    private static readonly DateOnly Day = new(2026, 5, 21);

    private static readonly IReadOnlyDictionary<Guid, string> Titles = new Dictionary<Guid, string>
    {
        [DailyId] = "Morning routine",
        [TodoId] = "Buy milk",
        [HabitId] = "Meditate"
    };

    [Fact]
    public void BuildPeriodOptions_without_completed_dailies_returns_rolling_and_current_year()
    {
        var options = ActivityStatisticsCalculator.BuildPeriodOptions(new DateOnly(2026, 11, 28), []);

        options.Should().HaveCount(2, "an empty event list must not look like a year-1 completion");
        options[0].Key.Should().Be(DailyGraphPeriods.Rolling370Days);
        options[1].Key.Should().Be(DailyGraphPeriods.ForCalendarYear(2026));
    }

    [Fact]
    public void BuildPeriodOptions_starts_at_the_first_completed_daily_year()
    {
        var rows = new[]
        {
            new UserActivityEventRecord(
                new DateTimeOffset(2024, 3, 1, 12, 0, 0, TimeSpan.Zero),
                ActivityEventType.DailyComplete,
                DailyId,
                null),
            new UserActivityEventRecord(
                new DateTimeOffset(2025, 3, 1, 12, 0, 0, TimeSpan.Zero),
                ActivityEventType.DailyComplete,
                DailyId,
                null)
        };

        var options = ActivityStatisticsCalculator.BuildPeriodOptions(new DateOnly(2026, 11, 28), rows);

        options.Select(o => o.Key).Should().Equal(
            DailyGraphPeriods.Rolling370Days,
            DailyGraphPeriods.ForCalendarYear(2026),
            DailyGraphPeriods.ForCalendarYear(2025),
            DailyGraphPeriods.ForCalendarYear(2024));
    }

    [Fact]
    public void BuildDayDetail_daily_complete_then_uncomplete_shows_nothing_for_item()
    {
        var rows = new[]
        {
            Row(Day, 9, ActivityEventType.DailyComplete, DailyId),
            Row(Day, 10, ActivityEventType.DailyUncomplete, DailyId)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().BeEmpty();
        detail.FocusMinutesTotal.Should().Be(0);
        detail.Events.Should().NotContain(e => e.Label.Contains("undone", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildDayDetail_daily_complete_uncomplete_complete_shows_single_final_complete()
    {
        var rows = new[]
        {
            Row(Day, 9, ActivityEventType.DailyComplete, DailyId),
            Row(Day, 10, ActivityEventType.DailyUncomplete, DailyId),
            Row(Day, 14, ActivityEventType.DailyComplete, DailyId)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().ContainSingle();
        detail.Events[0].EventType.Should().Be(ActivityEventType.DailyComplete);
        detail.Events[0].OccurredAtUtc.Should().Be(At(Day, 14));
        detail.Events[0].BoardItemTitle.Should().Be("Morning routine");
        detail.Events[0].Label.Should().Be("Completed daily: Morning routine");
        detail.Events.Select(e => e.EventType).Should().NotContain(
            [ActivityEventType.DailyUncomplete, ActivityEventType.TodoUncomplete]);
    }

    [Fact]
    public void BuildDayDetail_todo_complete_then_uncomplete_shows_nothing_for_item()
    {
        var rows = new[]
        {
            Row(Day, 8, ActivityEventType.TodoComplete, TodoId),
            Row(Day, 11, ActivityEventType.TodoUncomplete, TodoId)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().BeEmpty();
    }

    [Fact]
    public void BuildDayDetail_todo_complete_uncomplete_complete_shows_single_final_complete()
    {
        var rows = new[]
        {
            Row(Day, 8, ActivityEventType.TodoComplete, TodoId),
            Row(Day, 9, ActivityEventType.TodoUncomplete, TodoId),
            Row(Day, 15, ActivityEventType.TodoComplete, TodoId)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().ContainSingle();
        detail.Events[0].EventType.Should().Be(ActivityEventType.TodoComplete);
        detail.Events[0].OccurredAtUtc.Should().Be(At(Day, 15));
    }

    [Fact]
    public void BuildDayDetail_mixed_day_keeps_habit_and_timer_when_daily_netted_out()
    {
        var rows = new[]
        {
            Row(Day, 7, ActivityEventType.DailyComplete, DailyId),
            Row(Day, 8, ActivityEventType.DailyUncomplete, DailyId),
            Row(Day, 9, ActivityEventType.HabitPlus, HabitId),
            Row(Day, 10, ActivityEventType.TimerSession, null, durationSeconds: 90)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().HaveCount(2);
        detail.Events[0].EventType.Should().Be(ActivityEventType.HabitPlus);
        detail.Events[0].Label.Should().Be("Habit +: Meditate");
        detail.Events[1].EventType.Should().Be(ActivityEventType.TimerSession);
        detail.FocusMinutesTotal.Should().Be(2);
    }

    [Fact]
    public void BuildDashboard_todo_complete_then_uncomplete_counts_zero_for_day()
    {
        var rows = new[]
        {
            Row(Day, 8, ActivityEventType.TodoComplete, TodoId),
            Row(Day, 11, ActivityEventType.TodoUncomplete, TodoId)
        };

        var dashboard = BuildDashboardForDay(rows);

        DayCount(dashboard, Day).Should().Be(0);
    }

    [Fact]
    public void BuildDashboard_todo_complete_uncomplete_complete_counts_one_for_day()
    {
        var rows = new[]
        {
            Row(Day, 8, ActivityEventType.TodoComplete, TodoId),
            Row(Day, 9, ActivityEventType.TodoUncomplete, TodoId),
            Row(Day, 15, ActivityEventType.TodoComplete, TodoId)
        };

        var dashboard = BuildDashboardForDay(rows);

        DayCount(dashboard, Day).Should().Be(1);
    }

    [Fact]
    public void BuildDashboard_negative_habit_tick_and_daily_skip_do_not_count_as_activity()
    {
        var rows = new[]
        {
            Row(Day, 9, ActivityEventType.HabitMinus, HabitId),
            Row(Day, 10, ActivityEventType.DailySkip, DailyId),
            Row(Day, 11, ActivityEventType.HabitPlus, HabitId)
        };

        var dashboard = BuildDashboardForDay(rows);

        DayCount(dashboard, Day).Should().Be(1);
        dashboard.TotalEvents.Should().Be(1);
    }

    [Fact]
    public void BuildHabitContributions_ignores_minus_ticks_and_carries_the_goal()
    {
        var habit = new HabitItemStatsDto(HabitId, "Meditate", Day, 3, HabitResetPeriod.Weekly);
        var rows = new[]
        {
            Row(Day, 9, ActivityEventType.HabitPlus, HabitId),
            Row(Day, 10, ActivityEventType.HabitMinus, HabitId),
            Row(Day, 11, ActivityEventType.TimerSession, HabitId, durationSeconds: 600)
        };

        var view = ActivityStatisticsCalculator.BuildHabitContributions(
            rows,
            [habit],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                Day,
                Day,
                Day));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.Heatmap.Single(c => c.Date == Day && c.InDataRange).Count.Should().Be(1);
        graph.ActiveDayCount.Should().Be(1);
        graph.TargetCount.Should().Be(3);
        graph.ResetPeriod.Should().Be(HabitResetPeriod.Weekly);
        graph.FocusMinutes.Should().Be(10);
    }

    [Fact]
    public void BuildHabitContributions_adds_streaks_and_available_periods()
    {
        var habit = new HabitItemStatsDto(HabitId, "Meditate", new DateOnly(2026, 5, 18), 2, HabitResetPeriod.Daily);
        var rows = new[]
        {
            Row(new DateOnly(2026, 5, 18), 9, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 18), 10, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 19), 9, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 19), 10, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 20), 9, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 21), 9, ActivityEventType.HabitPlus, HabitId)
        };
        var options = new List<DailyGraphPeriodOption>
        {
            new(DailyGraphPeriods.Rolling370Days, "Last 370 days"),
            new(DailyGraphPeriods.ForCalendarYear(2025), "2025"),
            new(DailyGraphPeriods.ForCalendarYear(2026), "2026")
        };

        var view = ActivityStatisticsCalculator.BuildHabitContributions(
            rows,
            [habit],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                options,
                new DateOnly(2026, 5, 18),
                new DateOnly(2026, 5, 21),
                new DateOnly(2026, 5, 21)));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.CurrentStreak.Should().Be(0);
        graph.PreviousStreak.Should().Be(2);
        graph.LongestStreak.Should().Be(2);
        graph.PeriodsMet.Should().Be(2);
        graph.PeriodsElapsed.Should().Be(4);
        graph.AvailablePeriodKeys.Should().Equal(
            DailyGraphPeriods.Rolling370Days,
            DailyGraphPeriods.ForCalendarYear(2026));
    }

    [Fact]
    public void BuildHabitContributions_carries_the_weekday_schedule()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);
        var habit = new HabitItemStatsDto(HabitId, "Gym", new DateOnly(2026, 5, 18), null, HabitResetPeriod.Daily, mask);
        var rows = new[]
        {
            Row(new DateOnly(2026, 5, 18), 9, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 20), 9, ActivityEventType.HabitPlus, HabitId),
            Row(new DateOnly(2026, 5, 22), 9, ActivityEventType.HabitPlus, HabitId)
        };

        var view = ActivityStatisticsCalculator.BuildHabitContributions(
            rows,
            [habit],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 5, 18),
                new DateOnly(2026, 5, 24),
                new DateOnly(2026, 5, 24)));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.Weekdays.Should().Be(mask);
        graph.CurrentStreak.Should().Be(3);
        graph.PeriodsElapsed.Should().Be(3);
    }

    [Fact]
    public void BuildHabitContributions_starts_the_grid_at_the_first_log()
    {
        var habit = new HabitItemStatsDto(HabitId, "Meditate", new DateOnly(2026, 5, 20));
        var rows = new[] { Row(new DateOnly(2026, 5, 18), 9, ActivityEventType.HabitPlus, HabitId) };

        var view = ActivityStatisticsCalculator.BuildHabitContributions(
            rows,
            [habit],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 5, 18),
                new DateOnly(2026, 5, 21),
                new DateOnly(2026, 5, 21)));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.Heatmap.Where(c => c.InDataRange).Min(c => c.Date).Should().Be(new DateOnly(2026, 5, 18));
        graph.PeriodDayCount.Should().Be(4);
    }

    [Fact]
    public void BuildDayDetail_uses_custom_label_when_board_title_missing()
    {
        var rows = new[] { Row(Day, 9, ActivityEventType.HabitPlus, HabitId, customLabel: "Meditate") };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, new Dictionary<Guid, string>());

        detail.Events.Should().ContainSingle();
        detail.Events[0].Label.Should().Be("Habit +: Meditate");
    }

    [Fact]
    public void BuildDayDetail_sums_focus_minutes_from_aggregated_timer_rows()
    {
        var rows = new[]
        {
            Row(Day, 10, ActivityEventType.TimerSession, null, durationSeconds: 60),
            Row(Day, 12, ActivityEventType.TimerSession, null, durationSeconds: 90)
        };

        var detail = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);

        detail.Events.Should().HaveCount(2);
        detail.FocusMinutesTotal.Should().Be(3);
    }

    private static ActivityDashboardDto BuildDashboardForDay(IReadOnlyList<UserActivityEventRecord> rows) =>
        ActivityStatisticsCalculator.BuildDashboard(
            rows,
            DailyGraphPeriods.Rolling370Days,
            Day,
            Day,
            Day);

    private static int DayCount(ActivityDashboardDto dashboard, DateOnly day) =>
        dashboard.Heatmap.First(c => c.Date == day && c.InDataRange).Count;

    private static UserActivityEventRecord Row(
        DateOnly day,
        int hourUtc,
        ActivityEventType type,
        Guid? boardItemId,
        int? durationSeconds = null,
        string? customLabel = null) =>
        new(At(day, hourUtc), type, boardItemId, durationSeconds, customLabel);

    [Fact]
    public void BuildDashboard_caps_range_and_grid_at_todayCutoff()
    {
        var start = new DateOnly(2026, 1, 1);
        var end = new DateOnly(2026, 12, 31);
        var todayCutoff = new DateOnly(2026, 5, 26);

        var dashboard = ActivityStatisticsCalculator.BuildDashboard(
            [],
            DailyGraphPeriods.ForCalendarYear(2026),
            start,
            end,
            todayCutoff);

        dashboard.RangeEnd.Should().Be(todayCutoff);
        dashboard.GridWeekColumns.Should().BeLessThan(53);
    }

    [Fact]
    public void BuildDailyContributions_resizes_based_on_earliest_daily_start_date()
    {
        var rangeStart = new DateOnly(2026, 1, 1);
        var rangeEnd = new DateOnly(2026, 12, 31);
        var todayCutoff = new DateOnly(2026, 5, 26);

        var dailies = new[]
        {
            new DailyItemStatsDto(Guid.NewGuid(), "Daily A", new DateOnly(2026, 5, 10), new DateOnly(2026, 5, 8)),
            new DailyItemStatsDto(Guid.NewGuid(), "Daily B", null, new DateOnly(2026, 5, 15))
        };

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            [],
            dailies,
            new ContributionsRangeContext(
                DailyGraphPeriods.ForCalendarYear(2026),
                [],
                rangeStart,
                rangeEnd,
                todayCutoff));

        view.RangeStart.Should().Be(new DateOnly(2026, 5, 10));
        view.RangeEnd.Should().Be(todayCutoff);
    }

    [Fact]
    public void BuildDailyContributions_marks_only_periods_reaching_item_start_as_available()
    {
        var todayCutoff = new DateOnly(2026, 8, 12);
        var options = new[]
        {
            new DailyGraphPeriodOption(DailyGraphPeriods.Rolling370Days, "Last 370 days"),
            new DailyGraphPeriodOption(DailyGraphPeriods.ForCalendarYear(2026), "2026"),
            new DailyGraphPeriodOption(DailyGraphPeriods.ForCalendarYear(2025), "2025")
        };

        var recent = new DailyItemStatsDto(Guid.NewGuid(), "Recent", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 1));
        var old = new DailyItemStatsDto(Guid.NewGuid(), "Old", null, new DateOnly(2024, 3, 10));

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            [],
            [recent, old],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                options,
                new DateOnly(2025, 8, 8),
                todayCutoff,
                todayCutoff));

        var recentGraph = view.Graphs.Single(g => g.BoardItemId == recent.Id);
        var oldGraph = view.Graphs.Single(g => g.BoardItemId == old.Id);

        recentGraph.AvailablePeriodKeys.Should().BeEquivalentTo("r370", "y2026");
        oldGraph.AvailablePeriodKeys.Should().BeEquivalentTo("r370", "y2026", "y2025");
    }

    [Fact]
    public void BuildDailyContributions_computes_current_previous_and_longest_streaks()
    {
        var todayCutoff = new DateOnly(2026, 5, 16);
        var dailyId = Guid.NewGuid();
        var daily = new DailyItemStatsDto(dailyId, "Daily", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 1));

        static UserActivityEventRecord Row(Guid id, DateOnly day, ActivityEventType type) =>
            new(new DateTimeOffset(day.Year, day.Month, day.Day, 12, 0, 0, TimeSpan.Zero), type, id, null, null);

        var rows = new[]
        {
            Row(dailyId, new DateOnly(2026, 5, 15), ActivityEventType.DailyComplete),
            Row(dailyId, new DateOnly(2026, 5, 14), ActivityEventType.DailyComplete),
            Row(dailyId, new DateOnly(2026, 5, 12), ActivityEventType.DailyComplete),
            Row(dailyId, new DateOnly(2026, 5, 11), ActivityEventType.DailyComplete),
            Row(dailyId, new DateOnly(2026, 5, 10), ActivityEventType.DailyComplete),
        };

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            rows,
            [daily],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 5, 1),
                todayCutoff,
                todayCutoff));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.CurrentStreak.Should().Be(2);
        graph.PreviousStreak.Should().Be(3);
        graph.LongestStreak.Should().Be(3);
    }

    [Fact]
    public void BuildDailyContributions_marks_due_days_per_schedule()
    {
        var start = new DateOnly(2026, 8, 3); // Monday
        var mask = DailyWeekdays.From(DayOfWeek.Monday);
        var daily = new DailyItemStatsDto(
            Guid.NewGuid(), "Weekly", start, start, DailyRepeatType.Weekly, 1, mask);

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            [],
            [daily],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 8, 1),
                new DateOnly(2026, 8, 12),
                new DateOnly(2026, 8, 12)));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 3)).Due.Should().BeTrue();
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 4)).Due.Should().BeFalse();
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 10)).Due.Should().BeTrue();
    }

    [Fact]
    public void BuildDailyContributions_shows_every_retro_completed_past_date_not_just_yesterday()
    {
        var todayCutoff = new DateOnly(2026, 8, 12);
        var dailyId = Guid.NewGuid();
        var daily = new DailyItemStatsDto(dailyId, "Daily", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 1));

        // The store saves retro check-ins as backdated events, one per date, like the server records them.
        var rows = new[]
        {
            new UserActivityEventRecord(DailyStreakCalculator.BackdatedDailyEventOccurredAt(new DateOnly(2026, 8, 5)), ActivityEventType.DailyComplete, dailyId, null, null),
            new UserActivityEventRecord(DailyStreakCalculator.BackdatedDailyEventOccurredAt(new DateOnly(2026, 8, 8)), ActivityEventType.DailyComplete, dailyId, null, null),
            new UserActivityEventRecord(DailyStreakCalculator.BackdatedDailyEventOccurredAt(new DateOnly(2026, 8, 11)), ActivityEventType.DailyComplete, dailyId, null, null),
        };

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            rows,
            [daily],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 8, 1),
                todayCutoff,
                todayCutoff));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 5)).Count.Should().BeGreaterThan(0);
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 8)).Count.Should().BeGreaterThan(0);
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 11)).Count.Should().BeGreaterThan(0);
        graph.Heatmap.Single(c => c.Date == new DateOnly(2026, 8, 9)).Count.Should().Be(0);
    }

    [Fact]
    public void BuildDailyContributions_marks_weekly_legacy_due_every_week_on_start_weekday()
    {
        // A weekly daily with no weekday mask repeats on the start date's weekday.
        var start = new DateOnly(2026, 1, 7); // Wednesday
        var todayCutoff = new DateOnly(2026, 12, 30);
        var daily = new DailyItemStatsDto(Guid.NewGuid(), "Weekly", start, start, DailyRepeatType.Weekly, 1, DailyWeekdays.None);

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            [],
            [daily],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 1, 1),
                todayCutoff,
                todayCutoff));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        var dueDates = graph.Heatmap.Where(c => c is { InDataRange: true, Due: true }).Select(c => c.Date).ToList();
        dueDates.Should().HaveCount(52);
        dueDates.Should().OnlyContain(d => d.DayOfWeek == DayOfWeek.Wednesday);
        dueDates.Should().Contain(new DateOnly(2026, 1, 7));
        dueDates.Should().Contain(new DateOnly(2026, 12, 30));
    }

    [Fact]
    public void BuildDailyContributions_marks_weekly_mask_due_every_week_on_selected_days()
    {
        var start = new DateOnly(2026, 1, 5); // Monday
        var mask = DailyWeekdays.From(DayOfWeek.Saturday);
        var todayCutoff = new DateOnly(2026, 3, 28); // Saturday
        var daily = new DailyItemStatsDto(Guid.NewGuid(), "Weekly", start, start, DailyRepeatType.Weekly, 1, mask);

        var view = ActivityStatisticsCalculator.BuildDailyContributions(
            [],
            [daily],
            new ContributionsRangeContext(
                DailyGraphPeriods.Rolling370Days,
                [],
                new DateOnly(2026, 1, 1),
                todayCutoff,
                todayCutoff));

        var graph = view.Graphs.Should().ContainSingle().Subject;
        var dueDates = graph.Heatmap.Where(c => c is { InDataRange: true, Due: true }).Select(c => c.Date).ToList();
        dueDates.Should().HaveCount(12);
        dueDates.Should().OnlyContain(d => d.DayOfWeek == DayOfWeek.Saturday);
    }

    [Fact]
    public void BuildDashboard_boundary_event_counts_on_local_day_not_utc_day()
    {
        var tz = new FixedOffsetTimeZoneService(TimeSpan.FromHours(2));
        // Local 00:30 on the 21st is UTC 22:30 on the 20th.
        var rows = new[]
        {
            new UserActivityEventRecord(At(Day.AddDays(-1), 22), ActivityEventType.HabitPlus, HabitId, null, null)
        };

        var local = ActivityStatisticsCalculator.BuildDashboard(
            rows, DailyGraphPeriods.Rolling370Days, Day, Day, Day, tz);
        DayCount(local, Day).Should().Be(1);

        var utc = ActivityStatisticsCalculator.BuildDashboard(
            rows, DailyGraphPeriods.Rolling370Days, Day, Day, Day);
        DayCount(utc, Day).Should().Be(0);
    }

    [Fact]
    public void BuildDayDetail_nets_toggles_on_local_day_across_utc_midnight()
    {
        var tz = new FixedOffsetTimeZoneService(TimeSpan.FromHours(2));
        // Both toggles happen on the same local day: 00:30 and 02:00 local on the 21st,
        // which are UTC 20th 22:30 and UTC 21st 00:00.
        var rows = new[]
        {
            Row(Day.AddDays(-1), 22, ActivityEventType.DailyComplete, DailyId),
            Row(Day, 0, ActivityEventType.DailyUncomplete, DailyId)
        };

        var local = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles, tz);
        local.Events.Should().BeEmpty();

        var utc = ActivityStatisticsCalculator.BuildDayDetail(Day, rows, Titles);
        utc.Events.Should().ContainSingle();
    }

    private static DateTimeOffset At(DateOnly day, int hourUtc) =>
        new(day.Year, day.Month, day.Day, hourUtc, 0, 0, TimeSpan.Zero);

    private sealed class FixedOffsetTimeZoneService(TimeSpan offset) : IUserTimeZoneService
    {
        public string? TimeZoneId => "UTC";
        public bool IsDetected => true;
        public void SetOverride(string? timeZoneId)
        {
        }
        public DateOnly LocalToday => DateOnly.FromDateTime(DateTime.UtcNow);
        public Task InitializeAsync() => Task.CompletedTask;
        public DateTimeOffset ConvertToLocal(DateTimeOffset utcTime) => utcTime.ToOffset(offset);
        public DateTimeOffset ConvertToUtc(DateTimeOffset localTime) => localTime.ToOffset(TimeSpan.Zero);
        public TimeSpan ConvertLocalTimeToUtc(TimeSpan localTime) => localTime;
        public TimeSpan ConvertUtcTimeToLocal(TimeSpan utcTime) => utcTime;
        public string GetTimeZoneAbbreviation() => "UTC";
    }
}
