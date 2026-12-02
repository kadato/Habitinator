using App.Shared.RCL.Models;
using App.Web.Data;
using App.Web.Services;

using FluentAssertions;

namespace App.Web.IntegrationTests;

/// <summary>
///     The server row projection feeds snapshots, deltas, and the data export. A missing field
///     here is invisible until a user exports or opens the edit dialog, so every stored field is
///     asserted directly.
/// </summary>
public class BoardPersistenceMappingTests
{
    private static readonly DateOnly Today = new(2026, 5, 6);
    private static readonly DateTimeOffset Created = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Updated = new(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);

    [Fact]
    public void HabitEntity_MapsEveryStoredField()
    {
        var entity = new BoardItemEntity
        {
            Id = Guid.NewGuid(),
            Section = BoardSection.Habit,
            Title = "Practice guitar",
            Notes = "twenty minutes",
            Tags = "music",
            ChecklistJson = """[{"text":"tune","done":false}]""",
            IsArchived = true,
            SortOrder = 3.25,
            CreatedAtUtc = Created,
            UpdatedAtUtc = Updated,
            Counter = 7,
            NegativeCounter = 2,
            TrackPlus = false,
            TrackMinus = false,
            ResetPeriod = (int)HabitResetPeriod.Monthly,
            HabitPeriodStart = Utc(2026, 5, 1),
            TargetCount = 12,
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Thursday)
        };

        var habit = BoardPersistenceService.ToStoredModel(entity, Today)
            .Should().BeOfType<HabitItem>().Subject;

        habit.Id.Should().Be(entity.Id);
        habit.Title.Should().Be("Practice guitar");
        habit.Notes.Should().Be("twenty minutes");
        habit.Tags.Should().Be("music");
        habit.ChecklistJson.Should().Be(entity.ChecklistJson);
        habit.IsArchived.Should().BeTrue();
        habit.SortOrder.Should().Be(3.25);
        habit.CreatedAtUtc.Should().Be(Created);
        habit.ServerUpdatedAtUtc.Should().Be(Updated);
        habit.Counter.Should().Be(7);
        habit.NegativeCounter.Should().Be(2);
        habit.TrackPlus.Should().BeFalse();
        habit.TrackMinus.Should().BeFalse();
        habit.ResetPeriod.Should().Be(HabitResetPeriod.Monthly);
        habit.HabitPeriodStart.Should().Be(new DateOnly(2026, 5, 1));
        habit.TargetCount.Should().Be(12);
        habit.HabitWeekdays.Should().Be(DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Thursday));
    }

    [Fact]
    public void DailyEntity_MapsEveryStoredField()
    {
        var entity = new BoardItemEntity
        {
            Id = Guid.NewGuid(),
            Section = BoardSection.Daily,
            Title = "Water the plants",
            Notes = "the fern too",
            Tags = "home",
            ChecklistJson = null,
            IsArchived = false,
            SortOrder = 1.75,
            CreatedAtUtc = Created,
            UpdatedAtUtc = Updated,
            IsCompleted = true,
            Counter = 6,
            DailyStartDate = Utc(2026, 4, 1),
            DailyRepeatType = (int)DailyRepeatType.Weekly,
            DailyRepeatInterval = 2,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Friday),
            DailyLastCompletedOn = Utc(2026, 5, 6),
            DailyPostponedUntil = Utc(2026, 5, 9),
            DailyPostponedFrom = Utc(2026, 5, 7),
            DailySkippedOn = Utc(2026, 5, 8)
        };

        var daily = BoardPersistenceService.ToStoredModel(entity, Today)
            .Should().BeOfType<DailyItem>().Subject;

        daily.Id.Should().Be(entity.Id);
        daily.Title.Should().Be("Water the plants");
        daily.Notes.Should().Be("the fern too");
        daily.Tags.Should().Be("home");
        daily.IsArchived.Should().BeFalse();
        daily.SortOrder.Should().Be(1.75);
        daily.CreatedAtUtc.Should().Be(Created);
        daily.ServerUpdatedAtUtc.Should().Be(Updated);
        daily.IsCompleted.Should().BeTrue();
        daily.Counter.Should().Be(6);
        daily.DailyStartDate.Should().Be(new DateOnly(2026, 4, 1));
        daily.DailyRepeat.Should().Be(DailyRepeatType.Weekly);
        daily.DailyRepeatInterval.Should().Be(2);
        daily.DailyWeekdays.Should().Be(DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Friday));
        daily.DailyLastCompletedOn.Should().Be(new DateOnly(2026, 5, 6));
        daily.DailyPostponedUntil.Should().Be(new DateOnly(2026, 5, 9));
        daily.DailyPostponedFrom.Should().Be(new DateOnly(2026, 5, 7));
        daily.DailySkippedOn.Should().Be(new DateOnly(2026, 5, 8));
    }

    [Fact]
    public void TodoEntity_ReadsTheDueDateFromTheSharedDateColumn()
    {
        var entity = new BoardItemEntity
        {
            Id = Guid.NewGuid(),
            Section = BoardSection.Todo,
            Title = "Book the dentist",
            Notes = "annual check",
            Tags = "health",
            IsArchived = true,
            SortOrder = 0.5,
            CreatedAtUtc = Created,
            UpdatedAtUtc = Updated,
            IsCompleted = true,
            DailyStartDate = Utc(2026, 6, 1),
            TodoRepeat = (int)TodoRepeatType.Monthly,
            TodoRepeatInterval = 2,
            TodoRepeatEndDate = Utc(2027, 6, 1),
            TodoLastCompletedOn = Utc(2026, 6, 1)
        };

        var todo = BoardPersistenceService.ToStoredModel(entity, Today)
            .Should().BeOfType<TodoItem>().Subject;

        todo.Id.Should().Be(entity.Id);
        todo.Title.Should().Be("Book the dentist");
        todo.Notes.Should().Be("annual check");
        todo.Tags.Should().Be("health");
        todo.IsArchived.Should().BeTrue();
        todo.SortOrder.Should().Be(0.5);
        todo.CreatedAtUtc.Should().Be(Created);
        todo.ServerUpdatedAtUtc.Should().Be(Updated);
        todo.IsCompleted.Should().BeTrue();
        todo.TodoDueDate.Should().Be(new DateOnly(2026, 6, 1));
        todo.TodoRepeat.Should().Be(TodoRepeatType.Monthly);
        todo.TodoRepeatInterval.Should().Be(2);
        todo.TodoRepeatEndDate.Should().Be(new DateOnly(2027, 6, 1));
        todo.TodoLastCompletedOn.Should().Be(new DateOnly(2026, 6, 1));
    }

    private static DateTime Utc(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
}
