using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public class HabitStreakCalculatorTests
{
    private static readonly DateOnly Today = new(2026, 11, 29);

    [Fact]
    public void No_logs_returns_no_streak()
    {
        var details = Compute(new DateOnly(2026, 11, 29), null, HabitResetPeriod.Daily);

        details.Should().Be(new HabitStreakDetails(0, 0, 0, 0, 1));
    }

    [Fact]
    public void Daily_hits_build_one_consecutive_streak()
    {
        var details = Compute(
            new DateOnly(2026, 11, 26),
            null,
            HabitResetPeriod.Daily,
            Day(2026, 11, 26),
            Day(2026, 11, 27),
            Day(2026, 11, 28),
            Day(2026, 11, 29));

        details.Should().Be(new HabitStreakDetails(4, 0, 4, 4, 4));
    }

    [Fact]
    public void An_open_today_keeps_yesterdays_streak_alive()
    {
        var details = Compute(
            new DateOnly(2026, 11, 24),
            null,
            HabitResetPeriod.Daily,
            Day(2026, 11, 24),
            Day(2026, 11, 25),
            Day(2026, 11, 26),
            Day(2026, 11, 27),
            Day(2026, 11, 28));

        details.Should().Be(new HabitStreakDetails(5, 0, 5, 5, 6));
    }

    [Fact]
    public void Missing_yesterday_ends_the_streak()
    {
        var details = Compute(
            new DateOnly(2026, 11, 20),
            null,
            HabitResetPeriod.Daily,
            Day(2026, 11, 20),
            Day(2026, 11, 21),
            Day(2026, 11, 24),
            Day(2026, 11, 25));

        details.Should().Be(new HabitStreakDetails(0, 2, 2, 4, 10));
    }

    [Fact]
    public void Previous_streak_is_the_finished_run_before_the_current_one()
    {
        var details = Compute(
            new DateOnly(2026, 11, 20),
            null,
            HabitResetPeriod.Daily,
            Day(2026, 11, 20),
            Day(2026, 11, 21),
            Day(2026, 11, 23),
            Day(2026, 11, 24),
            Day(2026, 11, 25),
            Day(2026, 11, 27),
            Day(2026, 11, 28));

        details.Should().Be(new HabitStreakDetails(2, 3, 3, 7, 10));
    }

    [Fact]
    public void Weekly_periods_start_on_monday_and_sum_their_days()
    {
        var details = Compute(
            new DateOnly(2026, 11, 2),
            2,
            HabitResetPeriod.Weekly,
            Day(2026, 11, 3, 2),
            Day(2026, 11, 10, 3),
            Day(2026, 11, 16, 1),
            Day(2026, 11, 18, 1));

        // The weeks of Nov 2, Nov 9, and Nov 16 each reached the goal of 2.
        // The week of Nov 23 is still open, so it does not break the streak.
        details.Should().Be(new HabitStreakDetails(3, 0, 3, 3, 4));
    }

    [Fact]
    public void Monthly_periods_use_calendar_months()
    {
        var details = Compute(
            new DateOnly(2026, 8, 15),
            null,
            HabitResetPeriod.Monthly,
            Day(2026, 8, 31),
            Day(2026, 9, 1));

        // August and September count separately. October is empty and closed.
        details.Should().Be(new HabitStreakDetails(0, 2, 2, 2, 4));
    }

    [Fact]
    public void Goal_requires_the_period_total_to_reach_the_target()
    {
        var details = Compute(
            new DateOnly(2026, 11, 27),
            3,
            HabitResetPeriod.Daily,
            Day(2026, 11, 27, 2),
            Day(2026, 11, 28, 3),
            Day(2026, 11, 29, 1));

        details.Should().Be(new HabitStreakDetails(1, 0, 1, 1, 3));
    }

    [Fact]
    public void A_zero_goal_behaves_like_no_goal()
    {
        var details = Compute(
            new DateOnly(2026, 11, 29),
            0,
            HabitResetPeriod.Daily,
            Day(2026, 11, 29, 1));

        details.Should().Be(new HabitStreakDetails(1, 0, 1, 1, 1));
    }

    [Fact]
    public void Imported_logs_before_creation_extend_the_first_period()
    {
        var details = Compute(
            new DateOnly(2026, 11, 27),
            null,
            HabitResetPeriod.Daily,
            Day(2026, 11, 26));

        details.Should().Be(new HabitStreakDetails(0, 1, 1, 1, 4));
    }

    [Fact]
    public void An_ancient_creation_date_is_capped()
    {
        var details = Compute(DateOnly.MinValue, null, HabitResetPeriod.Daily);

        details.PeriodsElapsed.Should().Be(DailySchedule.MaxHistoryDays + 1);
        details.Current.Should().Be(0);
        details.Longest.Should().Be(0);
    }

    [Fact]
    public void Weekday_schedule_skips_unscheduled_days()
    {
        var monday = new DateOnly(2026, 11, 23);
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        var details = ComputeOn(
            new DateOnly(2026, 11, 29),
            monday,
            null,
            HabitResetPeriod.Daily,
            mask,
            Day(2026, 11, 23),
            Day(2026, 11, 25),
            Day(2026, 11, 27));

        // Sunday is not scheduled, so the last scheduled day, Friday, is closed and met.
        details.Should().Be(new HabitStreakDetails(3, 0, 3, 3, 3));
    }

    [Fact]
    public void A_missed_scheduled_day_breaks_a_weekday_schedule()
    {
        var monday = new DateOnly(2026, 11, 23);
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        var details = ComputeOn(
            new DateOnly(2026, 11, 29),
            monday,
            null,
            HabitResetPeriod.Daily,
            mask,
            Day(2026, 11, 23),
            Day(2026, 11, 25));

        details.Should().Be(new HabitStreakDetails(0, 2, 2, 2, 3));
    }

    [Fact]
    public void A_scheduled_today_stays_open_until_it_is_logged()
    {
        var monday = new DateOnly(2026, 11, 23);
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        var details = ComputeOn(
            new DateOnly(2026, 11, 27),
            monday,
            null,
            HabitResetPeriod.Daily,
            mask,
            Day(2026, 11, 23),
            Day(2026, 11, 25));

        details.Should().Be(new HabitStreakDetails(2, 0, 2, 2, 3));
    }

    [Fact]
    public void Weekly_resets_ignore_the_daily_weekday_mask()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        var details = ComputeOn(
            new DateOnly(2026, 11, 29),
            new DateOnly(2026, 11, 2),
            2,
            HabitResetPeriod.Weekly,
            mask,
            Day(2026, 11, 3, 2),
            Day(2026, 11, 10, 2),
            Day(2026, 11, 16, 2));

        details.Should().Be(new HabitStreakDetails(3, 0, 3, 3, 4));
    }

    private static HabitStreakDetails Compute(
        DateOnly createdOn,
        int? targetCount,
        HabitResetPeriod period,
        params (DateOnly Day, int Count)[] logs)
    {
        return ComputeOn(Today, createdOn, targetCount, period, 0, logs);
    }

    private static HabitStreakDetails ComputeOn(
        DateOnly today,
        DateOnly createdOn,
        int? targetCount,
        HabitResetPeriod period,
        int weekdays,
        params (DateOnly Day, int Count)[] logs)
    {
        var byDay = logs.ToDictionary(x => x.Day, x => x.Count);
        return HabitStreakCalculator.Compute(createdOn, targetCount, period, today, byDay, weekdays);
    }

    private static (DateOnly Day, int Count) Day(int year, int month, int day, int count = 1) =>
        (new DateOnly(year, month, day), count);
}
