using System.Reflection;

using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

/// <summary>
///     Guards the one flat projection every storage path uses. The reflection checks fail when a
///     field is added to a section item or to <see cref="BoardItemFields" /> without a copy path.
/// </summary>
public class BoardItemFieldsTests
{
    private static readonly Guid Id = Guid.Parse("7f3f3f1e-58c9-4a41-9f0c-4d2b0f8a1c35");
    private static readonly DateTimeOffset Created = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Updated = new(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);

    [Fact]
    public void CopyFrom_CopiesEveryStoredField()
    {
        var source = new BoardItemFields
        {
            Id = Id,
            Section = BoardSection.Daily,
            Title = "Stretch",
            Notes = "before breakfast",
            Tags = "health,morning",
            ChecklistJson = """[{"text":"arms","done":false}]""",
            IsArchived = true,
            SortOrder = 12.5,
            ServerUpdatedAtUtc = Updated,
            CreatedAtUtc = Created,
            IsCompleted = true,
            Counter = 4,
            NegativeCounter = 1,
            TrackPlus = false,
            TrackMinus = false,
            ResetPeriod = HabitResetPeriod.Weekly,
            HabitPeriodStart = new DateOnly(2026, 5, 4),
            TargetCount = 8,
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Friday),
            DailyStartDate = new DateOnly(2026, 5, 1),
            DailyRepeat = DailyRepeatType.Weekly,
            DailyRepeatInterval = 3,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Tuesday),
            DailyLastCompletedOn = new DateOnly(2026, 5, 5),
            DailyPostponedUntil = new DateOnly(2026, 5, 8),
            DailyPostponedFrom = new DateOnly(2026, 5, 6),
            DailySkippedOn = new DateOnly(2026, 5, 7),
            TodoDueDate = new DateOnly(2026, 5, 9)
        };

        var copy = new BoardItemFields();
        copy.CopyFrom(source);

        ShouldMatchEveryProperty(source, copy);
    }

    [Fact]
    public void Habit_RoundTripsEveryField()
    {
        var habit = new HabitItem
        {
            Id = Id,
            Title = "Practice guitar",
            Notes = "twenty minutes",
            Tags = "music",
            ChecklistJson = """[{"text":"tune","done":false}]""",
            IsArchived = true,
            SortOrder = 3.25,
            ServerUpdatedAtUtc = Updated,
            CreatedAtUtc = Created,
            Counter = 7,
            NegativeCounter = 2,
            TrackPlus = false,
            TrackMinus = false,
            ResetPeriod = HabitResetPeriod.Monthly,
            HabitPeriodStart = new DateOnly(2026, 5, 1),
            TargetCount = 12,
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Thursday)
        };

        var fields = new BoardItemFields();
        fields.CopyFrom(habit);

        var copy = fields.ToModel();

        copy.Should().BeOfType<HabitItem>();
        ShouldMatchEveryProperty(habit, copy);
    }

    [Fact]
    public void Daily_RoundTripsEveryField()
    {
        var daily = new DailyItem
        {
            Id = Id,
            Title = "Water the plants",
            Notes = "the fern too",
            Tags = "home",
            ChecklistJson = """[{"text":"fern","done":true,"doneOn":"2026-05-06"}]""",
            IsArchived = true,
            SortOrder = 1.75,
            ServerUpdatedAtUtc = Updated,
            CreatedAtUtc = Created,
            IsCompleted = true,
            Counter = 6,
            DailyStartDate = new DateOnly(2026, 4, 1),
            DailyRepeat = DailyRepeatType.Weekly,
            DailyRepeatInterval = 2,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Friday),
            DailyLastCompletedOn = new DateOnly(2026, 5, 6),
            DailyPostponedUntil = new DateOnly(2026, 5, 9),
            DailyPostponedFrom = new DateOnly(2026, 5, 7),
            DailySkippedOn = new DateOnly(2026, 5, 8)
        };

        var fields = new BoardItemFields();
        fields.CopyFrom(daily);

        var copy = fields.ToModel();

        copy.Should().BeOfType<DailyItem>();
        ShouldMatchEveryProperty(daily, copy);
    }

    [Fact]
    public void Todo_RoundTripsEveryField()
    {
        var todo = new TodoItem
        {
            Id = Id,
            Title = "Book the dentist",
            Notes = "annual check",
            Tags = "health",
            ChecklistJson = """[{"text":"find clinic","done":true}]""",
            IsArchived = true,
            SortOrder = 0.5,
            ServerUpdatedAtUtc = Updated,
            CreatedAtUtc = Created,
            IsCompleted = true,
            TodoDueDate = new DateOnly(2026, 6, 1)
        };

        var fields = new BoardItemFields();
        fields.CopyFrom(todo);

        var copy = fields.ToModel();

        copy.Should().BeOfType<TodoItem>();
        ShouldMatchEveryProperty(todo, copy);
    }

    [Fact]
    public void HabitToModel_NormalizesLegacyResetPeriodAndFullWeekdayMask()
    {
        var fields = new BoardItemFields
        {
            Section = BoardSection.Habit,
            Title = "Legacy",
            ResetPeriod = (HabitResetPeriod)99,
            HabitWeekdays = DailyWeekdays.All
        };

        var habit = fields.ToModel().Should().BeOfType<HabitItem>().Subject;

        habit.ResetPeriod.Should().Be(HabitResetPeriod.Daily);
        habit.HabitWeekdays.Should().Be(HabitSchedule.EveryDay);
    }

    [Fact]
    public void DailyToModel_NormalizesRepeatAndClampsInterval()
    {
        var low = new BoardItemFields
        {
            Section = BoardSection.Daily,
            Title = "Legacy",
            DailyRepeat = (DailyRepeatType)99,
            DailyRepeatInterval = 0,
            DailyWeekdays = 0b1000_0000
        }.ToModel().Should().BeOfType<DailyItem>().Subject;

        low.DailyRepeat.Should().Be(DailyRepeatType.Daily);
        low.DailyRepeatInterval.Should().Be(1);
        low.DailyWeekdays.Should().Be(DailyWeekdays.None);

        var high = new BoardItemFields
        {
            Section = BoardSection.Daily,
            Title = "Legacy",
            DailyRepeatInterval = 5_000
        }.ToModel().Should().BeOfType<DailyItem>().Subject;

        high.DailyRepeatInterval.Should().Be(999);
    }

    [Fact]
    public void ToModel_RejectsUnknownSection()
    {
        var fields = new BoardItemFields { Section = (BoardSection)99, Title = "Nowhere" };

        var act = () => fields.ToModel();

        act.Should().Throw<InvalidOperationException>();
    }

    private static void ShouldMatchEveryProperty(BoardItemFields expected, BoardItemFields actual)
    {
        foreach (var property in typeof(BoardItemFields).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            property.GetValue(actual).Should().Be(property.GetValue(expected), property.Name);
        }
    }

    private static void ShouldMatchEveryProperty(BoardItem expected, BoardItem actual)
    {
        foreach (var property in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            property.GetValue(actual).Should().Be(property.GetValue(expected), property.Name);
        }
    }
}
