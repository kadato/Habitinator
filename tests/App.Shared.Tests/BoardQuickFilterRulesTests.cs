using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class BoardQuickFilterRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);

    [Fact]
    public void DueNow_keeps_today_daily_and_open_todos_due_today_or_earlier()
    {
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Workout",
            DailyStartDate = Today,
        };
        var overdueTodo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Return books",
            TodoDueDate = Today.AddDays(-2),
        };
        var todayTodo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Buy milk",
            TodoDueDate = Today,
        };
        var futureTodo = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Plan trip",
            TodoDueDate = Today.AddDays(2),
        };

        BoardQuickFilterRules.Matches(BoardSection.Daily, daily, BoardQuickFilter.DueNow, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, overdueTodo, BoardQuickFilter.DueNow, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, todayTodo, BoardQuickFilter.DueNow, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, futureTodo, BoardQuickFilter.DueNow, Today).Should().BeFalse();
    }

    [Fact]
    public void DueNow_keeps_completed_todos_out()
    {
        var done = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Done",
            IsCompleted = true,
            TodoDueDate = Today,
        };

        BoardQuickFilterRules.Matches(BoardSection.Todo, done, BoardQuickFilter.DueNow, Today).Should().BeFalse();
    }

    [Fact]
    public void DueNow_keeps_a_habit_scheduled_today_and_drops_one_scheduled_elsewhere()
    {
        var due = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
            HabitWeekdays = DailyWeekdays.From(Today.DayOfWeek),
        };
        var notDue = due with { HabitWeekdays = DailyWeekdays.From(Today.AddDays(1).DayOfWeek) };

        BoardQuickFilterRules.Matches(BoardSection.Habit, due, BoardQuickFilter.DueNow, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Habit, notDue, BoardQuickFilter.DueNow, Today).Should().BeFalse();
    }

    [Fact]
    public void DueNow_drops_a_habit_whose_goal_is_already_met()
    {
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            HabitWeekdays = DailyWeekdays.From(Today.DayOfWeek),
            TargetCount = 2,
            Counter = 2,
        };

        BoardQuickFilterRules.Matches(BoardSection.Habit, habit, BoardQuickFilter.DueNow, Today).Should().BeFalse();
    }

    [Fact]
    public void Overdue_hides_habits_and_keeps_only_past_open_todos()
    {
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
        };
        var overdue = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Return books",
            TodoDueDate = Today.AddDays(-1),
        };
        var today = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Buy milk",
            TodoDueDate = Today,
        };

        BoardQuickFilterRules.Matches(BoardSection.Habit, habit, BoardQuickFilter.Overdue, Today).Should().BeFalse();
        BoardQuickFilterRules.Matches(BoardSection.Todo, overdue, BoardQuickFilter.Overdue, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, today, BoardQuickFilter.Overdue, Today).Should().BeFalse();
    }

    [Fact]
    public void ThisWeek_keeps_items_due_inside_seven_days_and_drops_later_ones()
    {
        var inside = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Inside",
            TodoDueDate = Today.AddDays(3),
        };
        var lastDay = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Last day",
            TodoDueDate = Today.AddDays(6),
        };
        var outside = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Outside",
            TodoDueDate = Today.AddDays(7),
        };

        BoardQuickFilterRules.Matches(BoardSection.Todo, inside, BoardQuickFilter.ThisWeek, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, lastDay, BoardQuickFilter.ThisWeek, Today).Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, outside, BoardQuickFilter.ThisWeek, Today).Should().BeFalse();
    }

    [Fact]
    public void ThisWeek_keeps_a_habit_with_a_schedule()
    {
        var habit = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Saturday),
        };

        BoardQuickFilterRules.Matches(BoardSection.Habit, habit, BoardQuickFilter.ThisWeek, Today).Should().BeTrue();
    }

    [Fact]
    public void ThisWeek_keeps_a_weekly_daily_scheduled_inside_the_window()
    {
        var scheduledDay = Today.AddDays(3);
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Weekly,
            DailyWeekdays = DailyWeekdays.From(scheduledDay.DayOfWeek),
        };

        BoardQuickFilterRules.Matches(BoardSection.Daily, daily, BoardQuickFilter.ThisWeek, Today).Should().BeTrue();
    }

    [Fact]
    public void HighPriority_keeps_high_and_urgent_items_in_every_section()
    {
        var habit = new HabitItem { Id = Guid.NewGuid(), Title = "Run", Priority = BoardPriority.High };
        var daily = new DailyItem { Id = Guid.NewGuid(), Title = "Stretch", Priority = BoardPriority.Urgent };
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "File taxes", Priority = BoardPriority.Low };

        BoardQuickFilterRules.Matches(BoardSection.Habit, habit, BoardQuickFilter.HighPriority, Today)
            .Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Daily, daily, BoardQuickFilter.HighPriority, Today)
            .Should().BeTrue();
        BoardQuickFilterRules.Matches(BoardSection.Todo, todo, BoardQuickFilter.HighPriority, Today)
            .Should().BeFalse();
        BoardQuickFilterRules.Matches(BoardSection.Todo, todo with { Priority = BoardPriority.None },
            BoardQuickFilter.HighPriority, Today).Should().BeFalse();
    }

    [Fact]
    public void HighPriority_keeps_a_completed_item_out_of_the_due_filters()
    {
        // Priority is independent of completion, so a done item still matches while the
        // due-window filters ignore it. This keeps the quick filter honest for finished work.
        var done = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Done but urgent",
            IsCompleted = true,
            Priority = BoardPriority.Urgent,
        };

        BoardQuickFilterRules.Matches(BoardSection.Todo, done, BoardQuickFilter.DueNow, Today).Should().BeFalse();
        BoardQuickFilterRules.Matches(BoardSection.Todo, done, BoardQuickFilter.HighPriority, Today).Should().BeTrue();
    }

    [Fact]
    public void All_keeps_everything()
    {
        var future = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Later",
            TodoDueDate = Today.AddDays(30),
        };

        BoardQuickFilterRules.Matches(BoardSection.Todo, future, BoardQuickFilter.All, Today).Should().BeTrue();
    }
}
