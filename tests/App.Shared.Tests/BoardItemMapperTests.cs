using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public class BoardItemMapperTests
{
    private static readonly DateOnly Today = new(2026, 10, 1);

    [Fact]
    public void Daily_CompletedToday_StaysCompleted()
    {
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", DailyLastCompletedOn = Today };

        BoardItemMapper.WithLocalDay(item, Today).IsCompleted.Should().BeTrue();
    }

    [Fact]
    public void Daily_CompletedYesterday_IsNotCompleted()
    {
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", DailyLastCompletedOn = Today.AddDays(-1) };

        BoardItemMapper.WithLocalDay(item, Today).IsCompleted.Should().BeFalse();
    }

    [Fact]
    public void Daily_LegacyCompletedWithoutDate_StaysCompleted()
    {
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", IsCompleted = true };

        BoardItemMapper.WithLocalDay(item, Today).IsCompleted.Should().BeTrue();
    }

    [Fact]
    public void Daily_SubtaskCheckedToday_StaysChecked()
    {
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Warm up", IsDone: true, DoneOn: Today),
            new DailyChecklistItem(Guid.NewGuid(), "Run"),
        ]);
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", ChecklistJson = checklist };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        var rows = DailyChecklistJson.Parse(mapped.ChecklistJson);
        rows.Should().ContainSingle(x => x.Text == "Warm up").Which.IsDone.Should().BeTrue();
    }

    [Fact]
    public void Daily_SubtaskCheckedOnEarlierDay_IsNotChecked()
    {
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Warm up", IsDone: true, DoneOn: Today.AddDays(-1)),
        ]);
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", ChecklistJson = checklist };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        var rows = DailyChecklistJson.Parse(mapped.ChecklistJson);
        rows.Should().ContainSingle(x => x.Text == "Warm up").Which.IsDone.Should().BeFalse();
    }

    [Fact]
    public void Daily_LegacySubtaskCheckedWithoutDay_IsNotChecked()
    {
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Warm up", IsDone: true),
        ]);
        var item = new DailyItem { Id = Guid.NewGuid(), Title = "Run", ChecklistJson = checklist };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        DailyChecklistJson.Parse(mapped.ChecklistJson).Should().ContainSingle().Which.IsDone.Should().BeFalse();
    }

    [Fact]
    public void WeeklyDaily_SubtaskCheckedOnDueDay_StaysCheckedMidWeek()
    {
        var dueDay = Today.AddDays(-1);
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Warm up", IsDone: true, DoneOn: dueDay),
        ])!;
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Weekly review",
            ChecklistJson = checklist,
            DailyStartDate = dueDay,
            DailyRepeat = DailyRepeatType.Weekly
        };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        DailyChecklistJson.Parse(mapped.ChecklistJson).Should().ContainSingle().Which.IsDone.Should().BeTrue();
    }

    [Fact]
    public void WeeklyDaily_SubtaskCheckedLastCycle_ClearsOnNextDueDay()
    {
        var previousDue = Today.AddDays(-7);
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Warm up", IsDone: true, DoneOn: previousDue),
        ])!;
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Weekly review",
            ChecklistJson = checklist,
            DailyStartDate = previousDue,
            DailyRepeat = DailyRepeatType.Weekly
        };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        DailyChecklistJson.Parse(mapped.ChecklistJson).Should().ContainSingle().Which.IsDone.Should().BeFalse();
    }

    [Fact]
    public void Todo_SubtaskCheckedOnEarlierDay_StaysChecked()
    {
        var checklist = DailyChecklistJson.Serialize(
        [
            new DailyChecklistItem(Guid.NewGuid(), "Buy milk", IsDone: true, DoneOn: Today.AddDays(-1)),
        ]);
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Groceries", ChecklistJson = checklist };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        DailyChecklistJson.Parse(mapped.ChecklistJson).Should().ContainSingle().Which.IsDone.Should().BeTrue();
    }

    [Fact]
    public void Habit_StalePeriod_ShowsZeroAndCurrentAnchor()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            Counter = 5,
            NegativeCounter = 2,
            ResetPeriod = HabitResetPeriod.Daily,
            HabitPeriodStart = Today.AddDays(-1)
        };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        mapped.Counter.Should().Be(0);
        mapped.NegativeCounter.Should().Be(0);
        mapped.HabitPeriodStart.Should().Be(Today);
    }

    [Fact]
    public void Habit_CurrentPeriod_KeepsCounters()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Read",
            Counter = 5,
            NegativeCounter = 2,
            ResetPeriod = HabitResetPeriod.Daily,
            HabitPeriodStart = Today
        };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        mapped.Counter.Should().Be(5);
        mapped.NegativeCounter.Should().Be(2);
    }

    [Fact]
    public void Habit_LegacyNullAnchor_PreservesCounters()
    {
        var item = new HabitItem { Id = Guid.NewGuid(), Title = "Read", Counter = 5, ResetPeriod = HabitResetPeriod.Weekly };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        mapped.Counter.Should().Be(5);
        mapped.HabitPeriodStart.Should().Be(HabitResetSchedule.PeriodStartFor(Today, HabitResetPeriod.Weekly));
    }

    [Fact]
    public void Todo_PassesThroughUnchanged()
    {
        var item = new TodoItem { Id = Guid.NewGuid(), Title = "Milk", IsCompleted = true };

        BoardItemMapper.WithLocalDay(item, Today).Should().Be(item);
    }

    [Fact]
    public void Todo_CompletedRepeat_ReopensOnTheNextDueDay()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            TodoDueDate = Today.AddDays(-1),
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1,
            IsCompleted = true,
            TodoLastCompletedOn = Today.AddDays(-1)
        };

        var mapped = BoardItemMapper.WithLocalDay(item, Today);

        mapped.IsCompleted.Should().BeFalse();
        mapped.TodoDueDate.Should().Be(Today);
        mapped.TodoLastCompletedOn.Should().BeNull();
    }

    [Fact]
    public void Todo_CompletedRepeat_WaitsForTheNextOccurrence()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Pay rent",
            TodoDueDate = Today,
            TodoRepeat = TodoRepeatType.Monthly,
            TodoRepeatInterval = 1,
            IsCompleted = true,
            TodoLastCompletedOn = Today
        };

        BoardItemMapper.WithLocalDay(item, Today).Should().Be(item);
    }

    [Fact]
    public void Todo_CompletedRepeat_StaysCompletedPastTheEndDate()
    {
        var item = new TodoItem
        {
            Id = Guid.NewGuid(),
            Title = "Water plants",
            TodoDueDate = Today.AddDays(-1),
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1,
            TodoRepeatEndDate = Today.AddDays(-1),
            IsCompleted = true,
            TodoLastCompletedOn = Today.AddDays(-1)
        };

        BoardItemMapper.WithLocalDay(item, Today).Should().Be(item);
    }
}
