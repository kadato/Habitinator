using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public class DailyReminderTextTests
{
    [Fact]
    public void Build_IncludesDailiesDue_Today()
    {
        var today = new DateOnly(2026, 4, 1);
        var d = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Morning run",
            DailyStartDate = today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1
        };
        var snapshot = new BoardSnapshot([], [d], []);
        (var t, var body) = DailyReminderText.Build(snapshot, today, maxBodyLength: 4000);
        t.Should().Be(DailyReminderText.DefaultTitle);
        body.Should().Contain("Dailies due:");
        body.Should().Contain("Morning run");
    }

    [Fact]
    public void Build_IncludesTodo_WithDeadline_TodayOrOverdue()
    {
        var today = new DateOnly(2026, 4, 10);
        var todoDueToday = new TodoItem { Id = Guid.NewGuid(), Title = "Hand in form", TodoDueDate = today };
        var snapshot = new BoardSnapshot([], [], [todoDueToday]);
        (var _, var body) = DailyReminderText.Build(snapshot, today);
        body.Should().Contain("To-dos (deadline):");
        body.Should().Contain("Hand in form");
    }

    [Fact]
    public void Build_IncludesOverdue_Todo_Marked()
    {
        var today = new DateOnly(2026, 4, 10);
        var oldDue = new DateOnly(2026, 4, 1);
        var t = new TodoItem { Id = Guid.NewGuid(), Title = "Late", TodoDueDate = oldDue };
        var snapshot = new BoardSnapshot([], [], [t]);
        (var _, var body) = DailyReminderText.Build(snapshot, today, "dd/MM/yyyy");
        body.Should().Contain("overdue");
        body.Should().Contain("01/04/2026");
    }

    [Fact]
    public void Build_Empty_When_Nothing_Due()
    {
        var today = new DateOnly(2026, 4, 1);
        var done = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Done",
            IsCompleted = true,
            DailyStartDate = today,
            DailyRepeat = DailyRepeatType.Monthly,
            DailyRepeatInterval = 1,
            DailyLastCompletedOn = today
        };
        var snapshot = new BoardSnapshot([], [done], [new TodoItem { Id = Guid.NewGuid(), Title = "No date" }]);
        (var t, var body) = DailyReminderText.Build(snapshot, today);
        t.Should().Be(DailyReminderText.DefaultTitle);
        body.Should().ContainEquivalentOf("no dailies due");
    }

    [Fact]
    public void Build_Includes_Tomorrow_Load()
    {
        var today = new DateOnly(2026, 4, 1);
        var daily = new DailyItem
        {
            Id = Guid.NewGuid(),
            Title = "Morning run",
            DailyStartDate = today,
            DailyRepeat = DailyRepeatType.Daily,
            DailyRepeatInterval = 1
        };
        var snapshot = new BoardSnapshot([], [daily], []);
        (var _, var body) = DailyReminderText.Build(snapshot, today.AddDays(-1));
        body.Should().Contain("Tomorrow:");
        body.Should().Contain("Open Upcoming to plan.");
    }
}
