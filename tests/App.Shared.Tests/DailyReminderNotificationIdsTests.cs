using App.Shared.RCL.Services;

using FluentAssertions;

namespace App.Shared.Tests;

public class DailyReminderNotificationIdsTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Fact]
    public void Assign_GivesEachDailyItsOwnIdInTheRange()
    {
        var actions = new[]
        {
            Action("00000000-0000-0000-0000-000000000000"),
            Action("00000000-0000-0000-0000-000000000001"),
            Action("00000000-0000-0000-0000-000000000002")
        };

        var ids = DailyReminderNotificationIds.Assign(actions);

        ids.Should().Equal(
            DailyReminderNotificationIds.FirstActionId + 5,
            DailyReminderNotificationIds.FirstActionId + 6,
            DailyReminderNotificationIds.FirstActionId + 7);
        ids.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Assign_KeepsTheOtherIds_WhenOneDailyIsCompleted()
    {
        var first = Action("00000000-0000-0000-0000-000000000000");
        var second = Action("00000000-0000-0000-0000-000000000001");
        var third = Action("00000000-0000-0000-0000-000000000002");

        var before = DailyReminderNotificationIds.Assign([first, second, third]);
        var after = DailyReminderNotificationIds.Assign([second, third]);

        after.Should().Equal(before[1], before[2]);
    }

    [Fact]
    public void Assign_KeepsTheIds_WhenThePlanOrderChanges()
    {
        var first = Action("00000000-0000-0000-0000-000000000000");
        var second = Action("00000000-0000-0000-0000-000000000001");

        var ascending = DailyReminderNotificationIds.Assign([first, second]);
        var descending = DailyReminderNotificationIds.Assign([second, first]);

        descending.Should().Equal(ascending[1], ascending[0]);
    }

    [Fact]
    public void Assign_ProbesTheNextFreeSlot_WhenTwoDailiesShareASlot()
    {
        // Both guids hash to slot 11 of the 20 slots.
        var actions = new[]
        {
            Action("11111111-1111-1111-1111-000000000000"),
            Action("11111111-1111-1111-1111-000000000014")
        };

        var ids = DailyReminderNotificationIds.Assign(actions);

        ids.Should().Equal(
            DailyReminderNotificationIds.FirstActionId + 11,
            DailyReminderNotificationIds.FirstActionId + 12);
    }

    [Fact]
    public void Assign_CapsTheListAtTheNotificationRange()
    {
        var actions = Enumerable.Range(0, 25)
            .Select(i => Action($"aaaaaaaa-aaaa-aaaa-aaaa-{i:000000000000}"))
            .ToList();

        var ids = DailyReminderNotificationIds.Assign(actions);

        ids.Should().HaveCount(DailyReminderNotificationIds.MaxActionNotifications);
        ids.Should().OnlyHaveUniqueItems();
        ids.Should().OnlyContain(id =>
            id >= DailyReminderNotificationIds.FirstActionId
            && id < DailyReminderNotificationIds.FirstActionId + DailyReminderNotificationIds.MaxActionNotifications);
    }

    [Fact]
    public void Assign_IsDeterministic()
    {
        var actions = new[]
        {
            Action("11111111-1111-1111-1111-000000000000"),
            Action("11111111-1111-1111-1111-000000000014"),
            Action("00000000-0000-0000-0000-000000000004")
        };

        DailyReminderNotificationIds.Assign(actions)
            .Should().Equal(DailyReminderNotificationIds.Assign(actions));
    }

    [Theory]
    [InlineData(42_001, true)]
    [InlineData(42_100, true)]
    [InlineData(42_119, true)]
    [InlineData(42_099, false)]
    [InlineData(42_120, false)]
    public void IsReminderId_CoversTheDigestAndTheActionRange(int notificationId, bool expected)
    {
        DailyReminderNotificationIds.IsReminderId(notificationId, 42_001)
            .Should().Be(expected);
    }

    private static DailyReminderActionPlan Action(string itemId) =>
        new(
            "A daily",
            string.Empty,
            new DailyReminderActionPayload(Guid.Parse(itemId), Today));
}
