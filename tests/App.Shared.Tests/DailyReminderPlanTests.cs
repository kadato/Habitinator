using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public class DailyReminderPlanTests
{
    private static readonly DateOnly Today = new(2026, 4, 1);

    [Fact]
    public void BuildPlan_OffersActions_ForSingleDueDaily()
    {
        var daily = DueDaily("Morning run");

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], []), Today);

        plan.CanAct.Should().BeTrue();
        plan.Action.Should().Be(new DailyReminderActionPayload(daily.Id, Today));
        plan.Body.Should().Contain("Dailies due:");
        plan.Body.Should().Contain("Done completes \"Morning run\". Skip skips it for today.");
    }

    [Fact]
    public void BuildPlan_NoActions_ForMultipleDueDailies()
    {
        var first = DueDaily("Morning run");
        var second = DueDaily("Evening walk");

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [first, second], []), Today);

        plan.CanAct.Should().BeFalse();
        plan.Action.Should().BeNull();
        plan.Body.Should().Contain("Morning run");
        plan.Body.Should().Contain("Evening walk");
        plan.Body.Should().NotContain("Done completes");
    }

    [Fact]
    public void BuildPlan_OffersActions_WhenDeadlineTodoIsDue()
    {
        var daily = DueDaily("Morning run");
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Hand in form", TodoDueDate = Today };

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], [todo]), Today);

        plan.CanAct.Should().BeTrue();
        plan.Body.Should().Contain("To-dos (deadline):");
        plan.Body.Should().Contain("Done completes \"Morning run\"");
    }

    [Fact]
    public void BuildPlan_OffersActions_WhenOnlyTomorrowTodoExists()
    {
        var daily = DueDaily("Morning run");
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Plan the week", TodoDueDate = Today.AddDays(1) };

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], [todo]), Today);

        plan.CanAct.Should().BeTrue();
        plan.Body.Should().Contain("Tomorrow:");
    }

    [Fact]
    public void BuildPlan_NoActions_WhenSingleDailyIsAlreadyCompleted()
    {
        var daily = DueDaily("Morning run") with
        {
            IsCompleted = true,
            DailyLastCompletedOn = Today
        };

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], []), Today);

        plan.CanAct.Should().BeFalse();
        plan.Action.Should().BeNull();
    }

    [Fact]
    public void BuildPlan_NoActions_WhenSingleDailyIsSkipped()
    {
        var daily = DueDaily("Morning run") with { DailySkippedOn = Today };

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], []), Today);

        plan.CanAct.Should().BeFalse();
        plan.Action.Should().BeNull();
    }

    [Fact]
    public void BuildPlan_KeepsTheBodyInsideItsLimit()
    {
        var daily = DueDaily(new string('x', 200));

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], []), Today, maxBodyLength: 60);

        plan.Body.Length.Should().BeLessThanOrEqualTo(60);
        plan.Body.Should().NotContain("Done completes");
    }

    [Fact]
    public void ActionPayload_RoundTripsThroughSharedJson()
    {
        var payload = new DailyReminderActionPayload(Guid.NewGuid(), Today);

        var json = SharedJson.Serialize(payload);
        var copy = SharedJson.Deserialize<DailyReminderActionPayload>(json);

        copy.Should().Be(payload);
    }

    private static DailyItem DueDaily(string title) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        DailyStartDate = Today,
        DailyRepeat = DailyRepeatType.Daily,
        DailyRepeatInterval = 1
    };
}
