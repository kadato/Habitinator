using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class HabitScheduleTests
{
    [Fact]
    public void Every_day_and_the_full_mask_both_mean_no_schedule()
    {
        HabitSchedule.Normalize(0).Should().Be(HabitSchedule.EveryDay);
        HabitSchedule.Normalize(DailyWeekdays.All).Should().Be(HabitSchedule.EveryDay);
        HabitSchedule.Normalize(255).Should().Be(HabitSchedule.EveryDay);

        HabitSchedule.HasSchedule(0).Should().BeFalse();
        HabitSchedule.HasSchedule(DailyWeekdays.All).Should().BeFalse();
    }

    [Fact]
    public void A_partial_mask_is_kept()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);

        HabitSchedule.Normalize(mask).Should().Be(mask);
        HabitSchedule.HasSchedule(mask).Should().BeTrue();
    }

    [Fact]
    public void Every_day_habit_is_scheduled_on_every_weekday()
    {
        foreach (var day in HabitSchedule.AllDays)
        {
            HabitSchedule.IsScheduledOn(HabitSchedule.EveryDay, day).Should().BeTrue();
        }
    }

    [Fact]
    public void Partial_mask_schedules_only_selected_weekdays()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Friday);

        HabitSchedule.IsScheduledOn(mask, DayOfWeek.Monday).Should().BeTrue();
        HabitSchedule.IsScheduledOn(mask, DayOfWeek.Friday).Should().BeTrue();
        HabitSchedule.IsScheduledOn(mask, DayOfWeek.Tuesday).Should().BeFalse();
    }

    [Fact]
    public void Goal_met_means_not_due_today()
    {
        var due = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday),
            TargetCount = 2,
            Counter = 1
        };
        var met = due with { Counter = 2 };

        HabitSchedule.IsDueOnDate(due, new DateOnly(2026, 11, 23)).Should().BeTrue();
        HabitSchedule.IsDueOnDate(met, new DateOnly(2026, 11, 23)).Should().BeFalse();
    }

    [Fact]
    public void A_habit_without_a_goal_stays_due_on_scheduled_days()
    {
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Stretch",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday),
            Counter = 12
        };

        HabitSchedule.IsDueOnDate(habit, new DateOnly(2026, 11, 23)).Should().BeTrue();
        HabitSchedule.IsDueOnDate(habit, new DateOnly(2026, 11, 24)).Should().BeFalse();
    }

    [Fact]
    public void Label_lists_days_in_week_order()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday);

        HabitSchedule.Label(mask).Should().Be("Mon, Wed, Fri");
        HabitSchedule.Label(HabitSchedule.EveryDay).Should().Be("Every day");
    }

    [Fact]
    public void Week_window_contains_any_selected_day()
    {
        var mask = DailyWeekdays.From(DayOfWeek.Sunday);

        HabitSchedule.IsScheduledWithinWeek(mask, new DateOnly(2026, 11, 23)).Should().BeTrue();
        HabitSchedule.IsScheduledWithinWeek(HabitSchedule.EveryDay, new DateOnly(2026, 11, 23)).Should().BeTrue();
    }
}
