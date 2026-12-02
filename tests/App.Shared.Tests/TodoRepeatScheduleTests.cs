using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class TodoRepeatScheduleTests
{
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    [Fact]
    public void A_to_do_without_a_repeat_has_no_next_occurrence()
    {
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.None, 1, null, null)
            .Should().BeNull();
        TodoRepeatSchedule.NextOccurrence(null, TodoRepeatType.Daily, 1, null, null)
            .Should().BeNull();
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), (TodoRepeatType)99, 1, null, null)
            .Should().BeNull();
    }

    [Fact]
    public void A_daily_repeat_moves_to_the_next_day()
    {
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Daily, 1, D(2026, 11, 1), null)
            .Should().Be(D(2026, 11, 2));
    }

    [Fact]
    public void A_weekly_repeat_keeps_the_weekday()
    {
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 3), TodoRepeatType.Weekly, 1, D(2026, 11, 3), null)
            .Should().Be(D(2026, 11, 10));
    }

    [Fact]
    public void The_interval_multiplies_the_period()
    {
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Daily, 3, D(2026, 11, 1), null)
            .Should().Be(D(2026, 11, 4));
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Weekly, 2, D(2026, 11, 1), null)
            .Should().Be(D(2026, 11, 15));
    }

    [Fact]
    public void A_monthly_repeat_uses_the_last_day_of_a_shorter_month()
    {
        TodoRepeatSchedule.NextOccurrence(D(2027, 1, 31), TodoRepeatType.Monthly, 1, D(2027, 1, 31), null)
            .Should().Be(D(2027, 2, 28));
        TodoRepeatSchedule.NextOccurrence(D(2028, 1, 31), TodoRepeatType.Monthly, 1, D(2028, 1, 31), null)
            .Should().Be(D(2028, 2, 29));
    }

    [Fact]
    public void A_yearly_repeat_clamps_a_leap_day()
    {
        TodoRepeatSchedule.NextOccurrence(D(2024, 2, 29), TodoRepeatType.Yearly, 1, D(2024, 2, 29), null)
            .Should().Be(D(2025, 2, 28));
    }

    [Fact]
    public void A_late_completion_skips_occurrences_that_already_passed()
    {
        // Due Nov 1, completed Nov 10. The Nov 2-9 occurrences are gone, and the next one is Nov 11.
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Daily, 1, D(2026, 11, 10), null)
            .Should().Be(D(2026, 11, 11));

        // A weekly to-do due Nov 1 and completed Nov 10 lands on the next Sunday.
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Weekly, 1, D(2026, 11, 10), null)
            .Should().Be(D(2026, 11, 15));

        // A monthly to-do due Jan 31 and completed Mar 1 skips February and lands on Mar 31.
        TodoRepeatSchedule.NextOccurrence(D(2027, 1, 31), TodoRepeatType.Monthly, 1, D(2027, 3, 1), null)
            .Should().Be(D(2027, 3, 31));
    }

    [Fact]
    public void An_early_completion_advances_from_the_due_date()
    {
        // Due Dec 5, completed Dec 1. The Dec 5 occurrence is done, so the next is Jan 5.
        TodoRepeatSchedule.NextOccurrence(D(2026, 12, 5), TodoRepeatType.Monthly, 1, D(2026, 12, 1), null)
            .Should().Be(D(2027, 1, 5));
    }

    [Fact]
    public void An_end_date_stops_the_series()
    {
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Weekly, 1, D(2026, 11, 1), D(2026, 11, 7))
            .Should().BeNull();
        TodoRepeatSchedule.NextOccurrence(D(2026, 11, 1), TodoRepeatType.Weekly, 1, D(2026, 11, 1), D(2026, 11, 8))
            .Should().Be(D(2026, 11, 8));
    }

    [Fact]
    public void RollForward_reopens_only_when_the_next_occurrence_is_due()
    {
        // Completed Nov 1, daily: Nov 2 is the next occurrence.
        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: true,
                D(2026, 11, 1),
                TodoRepeatType.Daily,
                1,
                D(2026, 11, 1),
                null,
                D(2026, 11, 1))
            .Should().BeNull();
        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: true,
                D(2026, 11, 1),
                TodoRepeatType.Daily,
                1,
                D(2026, 11, 1),
                null,
                D(2026, 11, 2))
            .Should().Be(D(2026, 11, 2));
    }

    [Fact]
    public void RollForward_ignores_an_open_to_do_or_a_missing_completion_day()
    {
        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: false,
                D(2026, 11, 1),
                TodoRepeatType.Daily,
                1,
                null,
                null,
                D(2026, 11, 10))
            .Should().BeNull();
        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: true,
                D(2026, 11, 1),
                TodoRepeatType.Daily,
                1,
                null,
                null,
                D(2026, 11, 10))
            .Should().BeNull();
    }

    [Fact]
    public void A_monthly_repeat_keeps_its_anchor_day_after_a_shorter_month()
    {
        TodoRepeatSchedule.NextOccurrence(D(2027, 2, 28), TodoRepeatType.Monthly, 1, D(2027, 2, 28), null, 31)
            .Should().Be(D(2027, 3, 31));
        TodoRepeatSchedule.NextOccurrence(D(2027, 4, 30), TodoRepeatType.Monthly, 1, D(2027, 4, 30), null, 31)
            .Should().Be(D(2027, 5, 31));
        TodoRepeatSchedule.NextOccurrence(D(2027, 2, 28), TodoRepeatType.Monthly, 1, D(2027, 2, 28), null)
            .Should().Be(D(2027, 3, 28));
    }

    [Fact]
    public void A_yearly_repeat_keeps_its_anchor_day_across_a_non_leap_year()
    {
        TodoRepeatSchedule.NextOccurrence(D(2025, 2, 28), TodoRepeatType.Yearly, 1, D(2025, 2, 28), null, 29)
            .Should().Be(D(2026, 2, 28));
        TodoRepeatSchedule.NextOccurrence(D(2027, 2, 28), TodoRepeatType.Yearly, 1, D(2027, 2, 28), null, 29)
            .Should().Be(D(2028, 2, 29));
    }

    [Fact]
    public void RollForward_keeps_the_anchor_day()
    {
        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: true,
                D(2027, 1, 31),
                TodoRepeatType.Monthly,
                1,
                D(2027, 1, 31),
                null,
                D(2027, 2, 28),
                31)
            .Should().Be(D(2027, 2, 28));

        TodoRepeatSchedule.RollForwardDueDate(
                isCompleted: true,
                D(2027, 2, 28),
                TodoRepeatType.Monthly,
                1,
                D(2027, 2, 28),
                null,
                D(2027, 3, 31),
                31)
            .Should().Be(D(2027, 3, 31));
    }

    [Fact]
    public void The_anchor_day_is_normalized_and_only_set_for_a_repeat()
    {
        TodoRepeatSchedule.NormalizeAnchorDay(31).Should().Be(31);
        TodoRepeatSchedule.NormalizeAnchorDay(0).Should().BeNull();
        TodoRepeatSchedule.NormalizeAnchorDay(32).Should().BeNull();
        TodoRepeatSchedule.AnchorDayFor(TodoRepeatType.Monthly, D(2027, 1, 31)).Should().Be(31);
        TodoRepeatSchedule.AnchorDayFor(TodoRepeatType.None, D(2027, 1, 31)).Should().BeNull();
        TodoRepeatSchedule.AnchorDayFor(TodoRepeatType.Monthly, null).Should().BeNull();
        TodoRepeatSchedule.EffectiveAnchorDay(TodoRepeatType.Monthly, D(2027, 2, 28), null).Should().Be(28);
        TodoRepeatSchedule.EffectiveAnchorDay(TodoRepeatType.Monthly, D(2027, 2, 28), 31).Should().Be(31);
        TodoRepeatSchedule.EffectiveAnchorDay(TodoRepeatType.None, D(2027, 2, 28), 31).Should().BeNull();
    }

    [Fact]
    public void Moving_the_due_date_reanchors_and_an_ordinary_edit_keeps_the_anchor()
    {
        var todo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Rent",
            TodoDueDate = new DateOnly(2027, 2, 28),
            TodoRepeat = TodoRepeatType.Monthly,
            TodoRepeatAnchorDay = 31
        };

        UpdateTodoArgs.From(todo).RepeatAnchorDay.Should().Be(31);
        UpdateTodoArgs.From(todo).WithDueDate(new DateOnly(2027, 3, 5)).RepeatAnchorDay.Should().Be(5);
        UpdateTodoArgs.From(todo).WithDueDate(null).RepeatAnchorDay.Should().BeNull();
    }

    [Fact]
    public void Normalize_clamps_the_interval_and_unknown_values()
    {
        TodoRepeatSchedule.Normalize((TodoRepeatType)99).Should().Be(TodoRepeatType.None);
        TodoRepeatSchedule.NormalizeInterval(0).Should().Be(1);
        TodoRepeatSchedule.NormalizeInterval(5_000).Should().Be(TodoRepeatSchedule.MaxInterval);
        TodoRepeatSchedule.EffectiveRepeat(TodoRepeatType.Daily, null).Should().Be(TodoRepeatType.None);
        TodoRepeatSchedule.EffectiveRepeat(TodoRepeatType.Daily, D(2026, 11, 1)).Should().Be(TodoRepeatType.Daily);
    }

    [Fact]
    public void Labels_name_the_period_and_count()
    {
        TodoRepeatSchedule.Label(TodoRepeatType.None, 1).Should().BeEmpty();
        TodoRepeatSchedule.Label(TodoRepeatType.Daily, 1).Should().Be("Daily");
        TodoRepeatSchedule.Label(TodoRepeatType.Weekly, 2).Should().Be("Every 2 weeks");
        TodoRepeatSchedule.UnitLabel(TodoRepeatType.Daily, 1).Should().Be("day");
        TodoRepeatSchedule.UnitLabel(TodoRepeatType.Daily, 2).Should().Be("days");
        TodoRepeatSchedule.UnitLabel(TodoRepeatType.Monthly, 1).Should().Be("month");
    }
}
