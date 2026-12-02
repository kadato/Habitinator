using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class UpcomingScheduleTests
{
    private static DailyItem NewDaily(
        string title,
        DateOnly? start,
        DailyRepeatType repeat,
        int interval,
        int weekdays = 0,
        DateOnly? lastCompleted = null,
        bool isCompleted = false) => new()
        {
            Id = Guid.NewGuid(),
            Title = title,
            IsCompleted = isCompleted,
            DailyStartDate = start,
            DailyRepeat = repeat,
            DailyRepeatInterval = interval,
            DailyLastCompletedOn = lastCompleted,
            DailyWeekdays = weekdays
        };

    private static TodoItem NewTodo(
        string title,
        DateOnly? due,
        bool done = false,
        TodoRepeatType repeat = TodoRepeatType.None,
        int interval = 1,
        DateOnly? lastCompleted = null,
        DateOnly? end = null) => new()
        {
            Id = Guid.NewGuid(),
            Title = title,
            IsCompleted = done,
            TodoDueDate = due,
            TodoRepeat = repeat,
            TodoRepeatInterval = interval,
            TodoLastCompletedOn = lastCompleted,
            TodoRepeatEndDate = end
        };

    [Fact]
    public void WalkForward_DailyInterval1_YieldsConsecutiveDays()
    {
        var days = DailySchedule.WalkScheduledDaysForward(
            new DateOnly(2024, 1, 1), DailyRepeatType.Daily, 1, new DateOnly(2024, 1, 1), 3).ToList();
        days.Should().Equal(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 2), new DateOnly(2024, 1, 3));
    }

    [Fact]
    public void WalkForward_WeeklyMask_YieldsOnlySelectedDays()
    {
        var start = new DateOnly(2024, 1, 1); // Monday
        var mask = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday);
        var days = DailySchedule.WalkScheduledDaysForward(
            start, DailyRepeatType.Weekly, 1, start, 8, mask).ToList();
        days.Should().Equal(
            new DateOnly(2024, 1, 1),
            new DateOnly(2024, 1, 3),
            new DateOnly(2024, 1, 5),
            new DateOnly(2024, 1, 8));
    }

    [Fact]
    public void WalkForward_ZeroOrNegativeWindow_YieldsNothing()
    {
        DailySchedule.WalkScheduledDaysForward(
            new DateOnly(2024, 1, 1), DailyRepeatType.Daily, 1, new DateOnly(2024, 1, 1), 0).Should().BeEmpty();
        DailySchedule.WalkScheduledDaysForward(
            new DateOnly(2024, 1, 1), DailyRepeatType.Daily, 1, new DateOnly(2024, 1, 1), -5).Should().BeEmpty();
    }

    [Fact]
    public void WalkForward_StopsAtMaxValue()
    {
        var days = DailySchedule.WalkScheduledDaysForward(
            null, DailyRepeatType.Daily, 1, DateOnly.MaxValue, 5).ToList();
        days.Should().Equal(DateOnly.MaxValue);
    }

    [Fact]
    public void GetUpcomingDays_TodayUsesDue_FutureUsesScheduled()
    {
        var today = new DateOnly(2024, 1, 8); // Monday
        var doneToday = NewDaily("Done", new DateOnly(2024, 1, 1), DailyRepeatType.Daily, 1, lastCompleted: today, isCompleted: true);
        var open = NewDaily("Open", new DateOnly(2024, 1, 1), DailyRepeatType.Daily, 1);
        var snapshot = new BoardSnapshot([], [doneToday, open], []);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 2);

        days.Should().HaveCount(2);
        days[0].IsToday.Should().BeTrue();
        days[0].Dailies.Select(d => d.Title).Should().Equal("Open");
        days[1].IsToday.Should().BeFalse();
        days[1].Dailies.Select(d => d.Title).Should().BeEquivalentTo("Done", "Open");
    }

    [Fact]
    public void GetUpcomingDays_PostponedWeeklyDaily_ShowsOnNewDayNotMovedFromDay()
    {
        var monday = new DateOnly(2024, 1, 8);
        var tuesday = monday.AddDays(1);
        var daily = NewDaily("Gym", monday, DailyRepeatType.Weekly, 1) with { DailyPostponedUntil = tuesday };
        var snapshot = new BoardSnapshot([], [daily], []);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, monday, 2);

        days[0].Dailies.Should().BeEmpty();
        days[1].Dailies.Select(d => d.Title).Should().Equal("Gym");
    }

    [Fact]
    public void GetUpcomingDays_GroupsTodosByDueDate_AndListsOverdueSeparately()
    {
        var today = new DateOnly(2024, 1, 8);
        var overdue = NewTodo("Late", today.AddDays(-2));
        var dueToday = NewTodo("Today", today);
        var dueTomorrow = NewTodo("Tomorrow", today.AddDays(1));
        var done = NewTodo("Done", today, done: true);
        var undated = NewTodo("Someday", null);
        var snapshot = new BoardSnapshot([], [], [overdue, dueToday, dueTomorrow, done, undated]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 2);
        days[0].TodosDue.Select(t => t.Title).Should().Equal("Today");
        days[1].TodosDue.Select(t => t.Title).Should().Equal("Tomorrow");

        UpcomingSchedule.GetOverdueTodos(snapshot, today).Select(t => t.Title).Should().Equal("Late");
    }

    [Fact]
    public void GetUpcomingDays_ClampsWindow()
    {
        var snapshot = new BoardSnapshot([], [], []);
        UpcomingSchedule.GetUpcomingDays(snapshot, new DateOnly(2024, 1, 1), 0).Should().HaveCount(1);
        UpcomingSchedule.GetUpcomingDays(snapshot, new DateOnly(2024, 1, 1), 500).Should().HaveCount(UpcomingSchedule.MaxDaysAhead);
    }

    [Fact]
    public void GetUpcomingDays_ListsFutureOccurrencesOfARepeatingTodo()
    {
        var today = new DateOnly(2024, 1, 8);
        var repeat = NewTodo("Water plants", today, repeat: TodoRepeatType.Daily, interval: 2);
        var snapshot = new BoardSnapshot([], [], [repeat]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 5);

        days[0].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
        days[1].TodosDue.Should().BeEmpty();
        days[2].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
        days[4].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
    }

    [Fact]
    public void GetUpcomingDays_CompletedRepeatStartsAtItsNextOccurrence()
    {
        var today = new DateOnly(2024, 1, 8);
        var repeat = NewTodo(
            "Water plants",
            today,
            done: true,
            repeat: TodoRepeatType.Daily,
            lastCompleted: today);
        var snapshot = new BoardSnapshot([], [], [repeat]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 3);

        days[0].TodosDue.Should().BeEmpty();
        days[1].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
    }

    [Fact]
    public void GetUpcomingDays_OverdueRepeatForecastsFromTomorrow()
    {
        // The overdue occurrence is in the overdue card, so the schedule forecast starts tomorrow.
        var today = new DateOnly(2024, 1, 8);
        var repeat = NewTodo("Water plants", new DateOnly(2024, 1, 1), repeat: TodoRepeatType.Daily);
        var snapshot = new BoardSnapshot([], [], [repeat]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 2);

        days[0].TodosDue.Should().BeEmpty();
        days[1].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
        UpcomingSchedule.GetOverdueTodos(snapshot, today).Select(t => t.Title).Should().Equal("Water plants");
    }

    [Fact]
    public void GetUpcomingDays_EndDateStopsTheForecast()
    {
        var today = new DateOnly(2024, 1, 8);
        var repeat = NewTodo(
            "Water plants",
            today,
            repeat: TodoRepeatType.Daily,
            end: today.AddDays(1));
        var snapshot = new BoardSnapshot([], [], [repeat]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 5);

        days[0].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
        days[1].TodosDue.Select(t => t.Title).Should().Equal("Water plants");
        days[2].TodosDue.Should().BeEmpty();
        days[4].TodosDue.Should().BeEmpty();
    }

    [Fact]
    public void TodoAppearsOn_KeepsOneOffAndCompletedOneOffOutOfTheForecast()
    {
        var today = new DateOnly(2024, 1, 8);
        var oneOff = NewTodo("Call plumber", today.AddDays(1));
        var doneOneOff = NewTodo("Done", today.AddDays(1), done: true);

        UpcomingSchedule.TodoAppearsOn(oneOff, today.AddDays(1), today).Should().BeTrue();
        UpcomingSchedule.TodoAppearsOn(oneOff, today, today).Should().BeFalse();
        UpcomingSchedule.TodoAppearsOn(doneOneOff, today.AddDays(1), today).Should().BeFalse();
    }

    [Fact]
    public void TodoAppearsOn_MonthlyRepeatClampsTheShortMonth()
    {
        var today = new DateOnly(2027, 1, 31);
        var repeat = NewTodo("Rent", today, repeat: TodoRepeatType.Monthly);
        var snapshot = new BoardSnapshot([], [], [repeat]);

        var days = UpcomingSchedule.GetUpcomingDays(snapshot, today, 30);

        days.Where(d => d.TodosDue.Count > 0).Select(d => d.Date)
            .Should().Equal(new DateOnly(2027, 1, 31), new DateOnly(2027, 2, 28));
    }

    [Fact]
    public void TodoAppearsOn_MonthlyRepeatKeepsTheAnchorDay()
    {
        var today = new DateOnly(2027, 1, 31);
        var anchored = NewTodo("Rent", today, repeat: TodoRepeatType.Monthly) with { TodoRepeatAnchorDay = 31 };

        UpcomingSchedule.TodoAppearsOn(anchored, new DateOnly(2027, 3, 31), today).Should().BeTrue();
        UpcomingSchedule.TodoAppearsOn(anchored, new DateOnly(2027, 3, 28), today).Should().BeFalse();
    }

    [Fact]
    public void DescribeDaily_CoversRepeatsAndMasks()
    {
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Daily, 1)).Should().Be("Daily");
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Daily, 3)).Should().Be("Every 3 days");
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Weekly, 1)).Should().Be("Weekly");
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Weekly, 2)).Should().Be("Every 2 weeks");
        UpcomingSchedule.DescribeDaily(NewDaily(
            "D", null, DailyRepeatType.Weekly, 1,
            DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday))).Should().Be("Mon, Wed, Fri");
        UpcomingSchedule.DescribeDaily(NewDaily(
            "D", null, DailyRepeatType.Weekly, 2,
            DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday))).Should().Be("Mon, Wed, every 2 weeks");
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Monthly, 1)).Should().Be("Monthly");
        UpcomingSchedule.DescribeDaily(NewDaily("D", null, DailyRepeatType.Yearly, 2)).Should().Be("Every 2 years");
    }
}
