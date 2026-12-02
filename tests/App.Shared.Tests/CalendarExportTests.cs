using System.Text;

using App.Shared.RCL.Models;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class CalendarExportTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);
    private static readonly DateTimeOffset GeneratedAt = new(2026, 12, 1, 10, 30, 0, TimeSpan.Zero);
    private static readonly Guid TodoId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DailyId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Build_Writes_A_Valid_Calendar_Wrapper()
    {
        var ics = Build(new BoardSnapshot([], [], []));

        ics.Should().StartWith("BEGIN:VCALENDAR\r\n");
        ics.Should().EndWith("END:VCALENDAR\r\n");
        ics.Should().Contain("VERSION:2.0\r\n");
        ics.Should().Contain("PRODID:-//Habitinator//Calendar export//EN\r\n");
        ics.Replace("\r\n", string.Empty, StringComparison.Ordinal).Should().NotContain("\n");
    }

    [Fact]
    public void Build_Writes_A_Dated_Todo_With_Escaped_Text()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Pay, rent; now",
            Notes = "Line one\nLine two",
            Tags = "home, money",
            TodoDueDate = new DateOnly(2026, 12, 3)
        };

        var ics = Build(new BoardSnapshot([], [], [todo]));

        ics.Should().Contain("BEGIN:VEVENT\r\n");
        ics.Should().Contain("UID:todo-11111111111111111111111111111111@habitinator\r\n");
        ics.Should().Contain("DTSTAMP:20261201T103000Z\r\n");
        ics.Should().Contain("DTSTART;VALUE=DATE:20261203\r\n");
        ics.Should().Contain("DTEND;VALUE=DATE:20261204\r\n");
        ics.Should().Contain("SUMMARY:Pay\\, rent\\; now\r\n");
        ics.Should().Contain("DESCRIPTION:Line one\\nLine two\r\n");
        ics.Should().Contain("CATEGORIES:home,money\r\n");
        ics.Should().Contain("X-HABITINATOR-SECTION:To-do\r\n");
    }

    [Fact]
    public void Build_Writes_One_Event_Per_Daily_Occurrence()
    {
        var daily = new DailyItem
        {
            Id = DailyId,
            Title = "Water",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1
        };

        var ics = Build(new BoardSnapshot([], [daily], []), daysAhead: 3);

        CountEvents(ics).Should().Be(3);
        ics.Should().Contain("UID:daily-22222222222222222222222222222222-20261201@habitinator\r\n");
        ics.Should().Contain("DTSTART;VALUE=DATE:20261201\r\n");
        ics.Should().Contain("DTSTART;VALUE=DATE:20261202\r\n");
        ics.Should().Contain("DTSTART;VALUE=DATE:20261203\r\n");
        ics.Should().NotContain("DTSTART;VALUE=DATE:20261204\r\n");
    }

    [Fact]
    public void Build_Honors_A_Weekly_Weekday_Mask()
    {
        var daily = new DailyItem
        {
            Id = DailyId,
            Title = "Gym",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Weekly,
            DailyRepeatInterval = 1,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday)
        };

        var ics = Build(new BoardSnapshot([], [daily], []), daysAhead: 7);

        var starts = StartDates(ics);
        starts.Should().Equal(
            new DateOnly(2026, 12, 2),
            new DateOnly(2026, 12, 4),
            new DateOnly(2026, 12, 7));
    }

    [Fact]
    public void Build_Moves_A_Postponed_Daily_Off_The_Original_Day()
    {
        var postponed = new DailyItem
        {
            Id = DailyId,
            Title = "Water",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1,
            DailyPostponedFrom = Today,
            DailyPostponedUntil = Today.AddDays(1)
        };

        var ics = Build(new BoardSnapshot([], [postponed], []), daysAhead: 2);

        StartDates(ics).Should().Equal(new DateOnly(2026, 12, 2));
        ics.Should().Contain("SUMMARY:Water");
    }

    [Fact]
    public void Build_Drops_A_Skipped_Day_But_Keeps_Later_Occurrences()
    {
        var skipped = new DailyItem
        {
            Id = DailyId,
            Title = "Read",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1,
            DailySkippedOn = Today
        };

        var ics = Build(new BoardSnapshot([], [skipped], []), daysAhead: 2);

        StartDates(ics).Should().Equal(new DateOnly(2026, 12, 2));
        ics.Should().Contain("SUMMARY:Read");
    }

    [Fact]
    public void Build_Skips_Completed_And_Undated_Todos_And_Habits()
    {
        var completed = new TodoItem
        {
            Id = TodoId,
            Title = "Done",
            IsCompleted = true,
            TodoDueDate = new DateOnly(2026, 12, 2)
        };
        var undated = new TodoItem
        {
            Id = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Title = "Someday"
        };
        var habit = new HabitItem
        {
            Id = Guid.Parse("55555555-5555-5555-5555-555555555555"),
            Title = "Stretch"
        };

        var ics = Build(new BoardSnapshot([habit], [], [completed, undated]));

        CountEvents(ics).Should().Be(0);
        ics.Should().NotContain("SUMMARY:Done");
        ics.Should().NotContain("SUMMARY:Someday");
        ics.Should().NotContain("SUMMARY:Stretch");
    }

    [Fact]
    public void Build_Folds_Long_And_Non_Ascii_Lines_At_Seventy_Five_Utf8_Bytes()
    {
        var longAscii = new string('A', 100);
        var longUnicode = new string('é', 50);
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = longAscii,
            Notes = longUnicode,
            TodoDueDate = new DateOnly(2026, 12, 2)
        };

        var ics = Build(new BoardSnapshot([], [], [todo]));

        foreach (var line in ics.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            Encoding.UTF8.GetByteCount(line).Should().BeLessThanOrEqualTo(75);
        }

        var unfolded = ics.Replace("\r\n ", string.Empty, StringComparison.Ordinal);
        unfolded.Should().Contain("SUMMARY:" + longAscii);
        unfolded.Should().Contain("DESCRIPTION:" + longUnicode);
    }

    [Fact]
    public void Build_Clamps_The_Daily_Window()
    {
        var daily = new DailyItem
        {
            Id = DailyId,
            Title = "Water",
            DailyStartDate = Today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1
        };
        var snapshot = new BoardSnapshot([], [daily], []);

        CountEvents(CalendarExport.Build(snapshot, Today, daysAhead: 0, GeneratedAt))
            .Should().Be(1);
        CountEvents(CalendarExport.Build(snapshot, Today, daysAhead: 10_000, GeneratedAt))
            .Should().Be(CalendarExport.MaxDaysAhead);
    }

    [Fact]
    public void Build_Writes_Upcoming_Occurrences_Of_A_Repeating_Todo()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Water the plants",
            TodoDueDate = new DateOnly(2026, 12, 3),
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1
        };

        var ics = Build(new BoardSnapshot([], [], [todo]), daysAhead: 5);

        StartDates(ics).Should().Equal(
            new DateOnly(2026, 12, 3),
            new DateOnly(2026, 12, 4),
            new DateOnly(2026, 12, 5));
        ics.Should().Contain("UID:todo-11111111111111111111111111111111@habitinator\r\n");
        ics.Should().Contain("UID:todo-11111111111111111111111111111111-20261204@habitinator\r\n");
    }

    [Fact]
    public void Build_Shows_An_Overdue_Occurrence_And_Resumes_The_Series_Today()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Water the plants",
            TodoDueDate = new DateOnly(2026, 11, 20),
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1
        };

        var ics = Build(new BoardSnapshot([], [], [todo]), daysAhead: 3);

        StartDates(ics).Should().Equal(
            new DateOnly(2026, 11, 20),
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 2),
            new DateOnly(2026, 12, 3));
    }

    [Fact]
    public void Build_Stops_A_Repeating_Todo_At_Its_End_Date()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Pay rent",
            TodoDueDate = new DateOnly(2026, 12, 1),
            TodoRepeat = TodoRepeatType.Weekly,
            TodoRepeatInterval = 1,
            TodoRepeatEndDate = new DateOnly(2026, 12, 8)
        };

        var ics = Build(new BoardSnapshot([], [], [todo]), daysAhead: 30);

        StartDates(ics).Should().Equal(
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 8));
    }

    [Fact]
    public void Build_Shows_The_Next_Occurrence_Of_A_Completed_Repeating_Todo()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Water the plants",
            TodoDueDate = new DateOnly(2026, 12, 1),
            TodoRepeat = TodoRepeatType.Daily,
            TodoRepeatInterval = 1,
            IsCompleted = true,
            TodoLastCompletedOn = new DateOnly(2026, 12, 1)
        };

        var ics = Build(new BoardSnapshot([], [], [todo]), daysAhead: 2);

        StartDates(ics).Should().ContainSingle().Which.Should().Be(new DateOnly(2026, 12, 2));
        ics.Should().Contain("UID:todo-11111111111111111111111111111111-20261202@habitinator\r\n");
    }

    [Fact]
    public void Build_Keeps_The_Monthly_Anchor_Day()
    {
        var todo = new TodoItem
        {
            Id = TodoId,
            Title = "Pay rent",
            TodoDueDate = new DateOnly(2026, 12, 31),
            TodoRepeat = TodoRepeatType.Monthly,
            TodoRepeatInterval = 1,
            TodoRepeatAnchorDay = 31
        };

        var ics = Build(new BoardSnapshot([], [], [todo]), daysAhead: 150);

        StartDates(ics).Should().Equal(
            new DateOnly(2026, 12, 31),
            new DateOnly(2027, 1, 31),
            new DateOnly(2027, 2, 28),
            new DateOnly(2027, 3, 31));
    }

    private static string Build(BoardSnapshot snapshot, int daysAhead = CalendarExport.DefaultDaysAhead) =>
        CalendarExport.Build(snapshot, Today, daysAhead, GeneratedAt);

    private static int CountEvents(string ics) =>
        ics.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Count(line => line == "BEGIN:VEVENT");

    private static List<DateOnly> StartDates(string ics) =>
        ics.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith("DTSTART;VALUE=DATE:", StringComparison.Ordinal))
            .Select(line => DateOnly.ParseExact(line["DTSTART;VALUE=DATE:".Length..], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
}
