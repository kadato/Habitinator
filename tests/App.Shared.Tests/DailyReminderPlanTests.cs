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
    }

    [Fact]
    public void BuildPlan_OffersActions_WhenDeadlineTodoIsDue()
    {
        var daily = DueDaily("Morning run");
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Hand in form", TodoDueDate = Today };

        var plan = DailyReminderText.BuildPlan(new BoardSnapshot([], [daily], [todo]), Today);

        plan.CanAct.Should().BeTrue();
        plan.Body.Should().Contain("To-dos:");
        plan.Body.Should().Contain("Hand in form");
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
    }

    [Fact]
    public void ActionPayload_RoundTripsThroughSharedJson()
    {
        var payload = new DailyReminderActionPayload(Guid.NewGuid(), Today);

        var json = SharedJson.Serialize(payload);
        var copy = SharedJson.Deserialize<DailyReminderActionPayload>(json);

        copy.Should().Be(payload);
    }

    [Fact]
    public void BuildPlanSet_KeepsTheDigestAction_ForOneDueDaily()
    {
        var daily = DueDaily("Morning run");

        var set = DailyReminderText.BuildPlanSet(new BoardSnapshot([], [daily], []), Today);

        set.HasPerDailyNotifications.Should().BeFalse();
        set.Digest.CanAct.Should().BeTrue();
        set.Digest.Action.Should().Be(new DailyReminderActionPayload(daily.Id, Today));
    }

    [Fact]
    public void BuildPlanSet_GivesEachDailyItsOwnNotification_ForMultipleDueDailies()
    {
        var walk = DueDaily("Evening walk");
        var run = DueDaily("Morning run");

        var set = DailyReminderText.BuildPlanSet(new BoardSnapshot([], [walk, run], []), Today);

        set.HasPerDailyNotifications.Should().BeTrue();
        set.Digest.CanAct.Should().BeFalse();
        set.Digest.Body.Should().Contain("Morning run").And.Contain("Evening walk");

        set.Actions.Select(action => action.Title).Should().Equal("Evening walk", "Morning run");
        set.Actions[0].Action.Should().Be(new DailyReminderActionPayload(walk.Id, Today));
        set.Actions[1].Action.Should().Be(new DailyReminderActionPayload(run.Id, Today));
        set.Actions.Should().OnlyContain(action => action.Body.Length == 0);
    }

    [Fact]
    public void BuildPlanSet_KeepsDeadlineTodosInTheDigest_ForMultipleDailies()
    {
        var first = DueDaily("Morning run");
        var second = DueDaily("Evening walk");
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "Hand in form", TodoDueDate = Today };

        var set = DailyReminderText.BuildPlanSet(new BoardSnapshot([], [first, second], [todo]), Today);

        set.Actions.Should().HaveCount(2);
        set.Digest.Body.Should().Contain("To-dos:").And.Contain("Hand in form");
    }

    [Fact]
    public void BuildPlanSet_HasNoActions_WhenNoDailyIsDue()
    {
        var set = DailyReminderText.BuildPlanSet(new BoardSnapshot([], [], []), Today);

        set.HasPerDailyNotifications.Should().BeFalse();
        set.Digest.CanAct.Should().BeFalse();
    }

    [Fact]
    public void BuildPlanSet_LeavesCompletedAndSkippedDailiesOut()
    {
        var completed = DueDaily("Morning run") with { IsCompleted = true, DailyLastCompletedOn = Today };
        var skipped = DueDaily("Evening walk") with { DailySkippedOn = Today };
        var open = DueDaily("Stretch");

        var set = DailyReminderText.BuildPlanSet(new BoardSnapshot([], [completed, skipped, open], []), Today);

        set.HasPerDailyNotifications.Should().BeFalse();
        set.Digest.Action.Should().Be(new DailyReminderActionPayload(open.Id, Today));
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
