using App.Shared.RCL.Models;
using App.Shared.Tests.TestDoubles;

using FluentAssertions;

namespace App.Shared.Tests;

public sealed class DailyRolloverTests
{
    private static readonly DateOnly s_today = new(2026, 8, 12); // Wednesday

    [Fact]
    public void GetOverdueSince_WeeklyMissedMonday_ReportsMondayOnWednesday()
    {
        var monday = new DateOnly(2026, 8, 10);
        var item = DailyTestData.NewDaily("Gym", DailyTestData.Utc(monday.AddDays(-14)), start: monday) with
        {
            DailyRepeat = DailyRepeatType.Weekly
        };

        DailyRollover.GetOverdueSince([item], s_today).Should().ContainKey(item.Id).WhoseValue.Should().Be(monday);
    }

    [Fact]
    public void GetOverdueSince_MissedOnlyYesterdayAndDueToday_StaysClean()
    {
        var item = DailyTestData.NewDaily("Vitamins", DailyTestData.Utc(s_today.AddDays(-10)));

        DailyRollover.GetOverdueSince([item], s_today, maxDaysBack: 1).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_MissedYesterdayButNotScheduledToday_IsOverdue()
    {
        var monday = new DateOnly(2026, 8, 10);
        var tuesday = new DateOnly(2026, 8, 11);
        var item = DailyTestData.NewDaily("Gym", DailyTestData.Utc(monday.AddDays(-14)), start: monday) with
        {
            DailyRepeat = DailyRepeatType.Weekly
        };

        DailyRollover.GetOverdueSince([item], tuesday, maxDaysBack: 1)
            .Should().ContainKey(item.Id).WhoseValue.Should().Be(monday);
    }

    [Fact]
    public void GetOverdueSince_CheckedToday_IsNotOverdue()
    {
        var item = DailyTestData.NewDaily("Done today", DailyTestData.Utc(s_today.AddDays(-10))) with
        {
            DailyLastCompletedOn = s_today
        };

        DailyRollover.GetOverdueSince([item], s_today).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_NeverCompleted_ReportsWindowStartNotOlder()
    {
        var item = DailyTestData.NewDaily("Old", DailyTestData.Utc(s_today.AddDays(-30)));

        var overdue = DailyRollover.GetOverdueSince([item], s_today);
        overdue.Should().ContainKey(item.Id).WhoseValue.Should().Be(s_today.AddDays(-7));
    }

    [Fact]
    public void GetOverdueSince_CompletedYesterday_IsNotOverdue()
    {
        var item = DailyTestData.NewDaily("Done yesterday", DailyTestData.Utc(s_today.AddDays(-10))) with
        {
            DailyLastCompletedOn = s_today.AddDays(-1)
        };

        DailyRollover.GetOverdueSince([item], s_today, maxDaysBack: 3).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_CompletedThreeDaysAgo_ReportsFirstMissAfterCompletion()
    {
        var item = DailyTestData.NewDaily("Stale", DailyTestData.Utc(s_today.AddDays(-10))) with
        {
            DailyLastCompletedOn = s_today.AddDays(-3)
        };

        DailyRollover.GetOverdueSince([item], s_today, maxDaysBack: 7)
            .Should().ContainKey(item.Id).WhoseValue.Should().Be(s_today.AddDays(-2));
    }

    [Fact]
    public void GetOverdueSince_LegacyCompletedWithoutDate_IsNotOverdue()
    {
        var item = DailyTestData.NewDaily("Legacy done", DailyTestData.Utc(s_today.AddDays(-10))) with
        {
            IsCompleted = true,
            DailyLastCompletedOn = null
        };

        DailyRollover.GetOverdueSince([item], s_today).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_NewDailyCreatedToday_IsNotOverdue()
    {
        var item = DailyTestData.NewDaily("Created today", DailyTestData.Utc(s_today));

        DailyRollover.GetOverdueSince([item], s_today).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_PostponedMovedFromDay_IsNotAMiss()
    {
        var targetDay = s_today.AddDays(1);
        var item = DailyTestData.NewDaily("Postponed", DailyTestData.Utc(s_today.AddDays(-10))) with
        {
            DailyLastCompletedOn = s_today.AddDays(-1),
            DailyPostponedUntil = targetDay
        };

        DailyRollover.GetOverdueSince([item], targetDay).Should().BeEmpty();
    }

    [Fact]
    public void GetOverdueSince_MissedPostponedNewDay_IsReported()
    {
        var monday = new DateOnly(2026, 8, 10);
        var tuesday = monday.AddDays(1);
        var wednesday = tuesday.AddDays(1);
        var item = DailyTestData.NewDaily("Gym", DailyTestData.Utc(monday.AddDays(-14)), start: monday) with
        {
            DailyRepeat = DailyRepeatType.Weekly,
            DailyLastCompletedOn = monday.AddDays(-7),
            DailyPostponedUntil = tuesday
        };

        DailyRollover.GetOverdueSince([item], wednesday, maxDaysBack: 3)
            .Should().ContainKey(item.Id).WhoseValue.Should().Be(tuesday);
    }

    [Fact]
    public void GetOverdueSince_ConsecutivePostponement_DoesNotReportMovedDays()
    {
        var monday = new DateOnly(2026, 8, 10);
        var tuesday = monday.AddDays(1);
        var wednesday = tuesday.AddDays(1);
        var item = DailyTestData.NewDaily("Postponed twice", DailyTestData.Utc(monday.AddDays(-10))) with
        {
            DailyLastCompletedOn = monday.AddDays(-1),
            DailyPostponedFrom = monday,
            DailyPostponedUntil = wednesday
        };

        DailyRollover.GetOverdueSince([item], wednesday, maxDaysBack: 3).Should().BeEmpty();
    }
}
