using App.Shared.RCL.Components;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Bunit;

using FluentAssertions;

using Microsoft.Extensions.DependencyInjection;

using MudBlazor.Services;

using NSubstitute;

namespace App.Shared.RCL.Tests;

public sealed class BoardItemCardOverdueTests : IAsyncDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly IUserDateFormatService _dateFormatService = Substitute.For<IUserDateFormatService>();

    public BoardItemCardOverdueTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<TestUserDayService>();
        _ctx.Services.AddSingleton<IUserDayService>(sp => sp.GetRequiredService<TestUserDayService>());
        _ctx.Services.AddSingleton(_dateFormatService);
        _dateFormatService.Format(Arg.Any<DateOnly>()).Returns("2026-08-11");
    }

    public async ValueTask DisposeAsync()
    {
        await _ctx.DisposeAsync();
    }

    [Fact]
    public void Renders_Overdue_Pill_With_Since_Date_For_Daily()
    {
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = new DateOnly(2026, 8, 3),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Daily)
            .Add(p => p.OverdueSince, new DateOnly(2026, 8, 11)));

        cut.Markup.Should().Contain("board-daily-overdue");
        cut.Markup.Should().Contain("Overdue since 2026-08-11");
    }

    [Fact]
    public void Habit_Card_Shows_The_Weekday_Schedule()
    {
        var monday = new DateOnly(2026, 11, 23);
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.Today, monday));

        var schedule = cut.Find(".board-habit-schedule");
        schedule.TextContent.Should().Contain("Mon, Wed, Fri");
        schedule.GetAttribute("title").Should().Be("Due today. Mon, Wed, Fri");
        schedule.ClassList.Should().Contain("board-habit-schedule--due");
    }

    [Fact]
    public void Habit_Card_Dims_A_Schedule_That_Is_Not_Due_Today()
    {
        var monday = new DateOnly(2026, 11, 23);
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            HabitWeekdays = DailyWeekdays.From(DayOfWeek.Tuesday),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit)
            .Add(p => p.Today, monday));

        var schedule = cut.Find(".board-habit-schedule");
        schedule.GetAttribute("title").Should().Be("Not due today. Tue");
        schedule.ClassList.Should().Contain("board-habit-schedule--off");
    }

    [Fact]
    public void Habit_Counter_Is_A_Live_Region()
    {
        var item = new HabitItem
        {
            Id = Guid.NewGuid(),
            Title = "Meditate",
            Counter = 3,
            NegativeCounter = 1,
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Habit));

        var status = cut.Find(".board-habit-counters [role='status']");
        status.TextContent.Should().Contain("Positive logs 3")
            .And.Contain("negative logs 1");
    }

    [Fact]
    public void Omits_Overdue_Pill_When_Not_Overdue()
    {
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = new DateOnly(2026, 8, 3),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Daily));

        cut.Markup.Should().NotContain("board-daily-overdue");
    }

    [Fact]
    public void Renders_Delayed_Pill_While_Postponed()
    {
        var today = new DateOnly(2026, 8, 11);
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = today.AddDays(-1),
            DailyPostponedUntil = today.AddDays(1),
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Daily)
            .Add(p => p.Today, today));

        cut.Markup.Should().Contain("board-daily-delayed");
        cut.Markup.Should().Contain("Delayed to tomorrow");
    }

    [Fact]
    public void Omits_Delayed_Pill_On_Target_Day()
    {
        var today = new DateOnly(2026, 8, 12);
        var item = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Gym",
            DailyStartDate = today.AddDays(-2),
            DailyPostponedUntil = today,
        };

        var cut = _ctx.Render<BoardItemCard>(parameters => parameters
            .Add(p => p.Item, item)
            .Add(p => p.Section, BoardSection.Daily)
            .Add(p => p.Today, today));

        cut.Markup.Should().NotContain("board-daily-delayed");
    }
}
