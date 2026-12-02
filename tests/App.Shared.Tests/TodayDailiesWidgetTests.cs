using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Shared.RCL.Services.Widgets;

using FluentAssertions;

namespace App.Shared.Tests;

public class TodayDailiesWidgetTests
{
    private static readonly DateOnly Today = new(2026, 4, 1);

    [Fact]
    public void Build_ShowsOnlyDailiesScheduledToday()
    {
        var due = Daily("Morning run", Today);
        var startsTomorrow = Daily("Laundry", Today.AddDays(1));

        var content = TodayDailiesWidget.Build(Snapshot(due, startsTomorrow), Today);

        content.Rows.Should().ContainSingle().Which.Title.Should().Be("Morning run");
        content.TotalCount.Should().Be(1);
    }

    [Fact]
    public void Build_MarksCompletedDailyAndKeepsItOutOfTheDueCount()
    {
        var daily = Daily("Morning run", Today) with { DailyLastCompletedOn = Today };

        var content = TodayDailiesWidget.Build(Snapshot(daily), Today);

        content.Rows.Should().ContainSingle().Which.IsDone.Should().BeTrue();
        content.DueCount.Should().Be(0);
    }

    [Fact]
    public void Build_MarksSkippedDailyAndKeepsItOutOfTheDueCount()
    {
        var daily = Daily("Rest day", Today) with { DailySkippedOn = Today };

        var content = TodayDailiesWidget.Build(Snapshot(daily), Today);

        content.Rows.Should().ContainSingle().Which.IsSkipped.Should().BeTrue();
        content.DueCount.Should().Be(0);
    }

    [Fact]
    public void Build_CountsDoneDailiesForTheHeaderProgress()
    {
        var done = Daily("Done", Today) with { DailyLastCompletedOn = Today };
        var skipped = Daily("Skipped", Today) with { DailySkippedOn = Today };
        var pending = Daily("Pending", Today);

        var content = TodayDailiesWidget.Build(Snapshot(done, skipped, pending), Today);

        content.DoneCount.Should().Be(1);
        content.DueCount.Should().Be(1);
        content.TotalCount.Should().Be(3);
    }

    [Fact]
    public void Build_TreatsYesterdayCompletionAsNotDoneToday()
    {
        var daily = Daily("Morning run", Today) with { DailyLastCompletedOn = Today.AddDays(-1) };

        var content = TodayDailiesWidget.Build(Snapshot(daily), Today);

        content.Rows.Should().ContainSingle().Which.IsDone.Should().BeFalse();
        content.DueCount.Should().Be(1);
    }

    [Fact]
    public void Build_MovesPostponedDailyToItsNewDay()
    {
        var daily = Daily("Deep clean", Today) with { DailyPostponedUntil = Today.AddDays(1) };

        var todayContent = TodayDailiesWidget.Build(Snapshot(daily), Today);
        var tomorrowContent = TodayDailiesWidget.Build(Snapshot(daily), Today.AddDays(1));

        todayContent.Rows.Should().BeEmpty();
        tomorrowContent.Rows.Should().ContainSingle().Which.Title.Should().Be("Deep clean");
    }

    [Fact]
    public void Build_OrdersPendingThenDoneThenSkipped()
    {
        var done = Daily("Done", Today) with { DailyLastCompletedOn = Today };
        var skipped = Daily("Skipped", Today) with { DailySkippedOn = Today };
        var pending = Daily("Pending", Today);

        var content = TodayDailiesWidget.Build(Snapshot(done, skipped, pending), Today);

        content.Rows.Select(row => row.Title).Should().Equal("Pending", "Done", "Skipped");
    }

    [Fact]
    public void Build_CapsTheRowsAndReportsTheRemainder()
    {
        DailyItem[] dailies = [.. Enumerable.Range(0, 8).Select(i => Daily($"Daily {i}", Today))];

        var content = TodayDailiesWidget.Build(Snapshot(dailies), Today, maxRows: 3);

        content.Rows.Should().HaveCount(3);
        content.TotalCount.Should().Be(8);
        content.HasMore.Should().BeTrue();
    }

    [Fact]
    public void Build_SignedOutSnapshotHasNoRows()
    {
        var snapshot = new TodayDailiesWidgetSnapshot(IsSignedIn: false, []);

        var content = TodayDailiesWidget.Build(snapshot, Today);

        content.IsSignedIn.Should().BeFalse();
        content.Rows.Should().BeEmpty();
        content.TotalCount.Should().Be(0);
    }

    [Fact]
    public void Snapshot_RoundTripsThroughSharedJson()
    {
        var daily = Daily("Morning run", Today) with
        {
            DailyLastCompletedOn = Today,
            DailyRepeat = DailyRepeatType.Weekly,
            DailyWeekdays = DailyWeekdays.From(DayOfWeek.Monday, DayOfWeek.Wednesday)
        };
        var snapshot = new TodayDailiesWidgetSnapshot(IsSignedIn: true, [daily]);

        var json = SharedJson.Serialize(snapshot);
        var restored = SharedJson.Deserialize<TodayDailiesWidgetSnapshot>(json);

        restored.Should().NotBeNull();
        restored.IsSignedIn.Should().BeTrue();
        restored.Dailies.Should().ContainSingle();
        var restoredDaily = restored.Dailies[0];
        restoredDaily.Id.Should().Be(daily.Id);
        restoredDaily.Title.Should().Be("Morning run");
        restoredDaily.DailyLastCompletedOn.Should().Be(Today);
        restoredDaily.DailyRepeat.Should().Be(DailyRepeatType.Weekly);
        restoredDaily.DailyWeekdays.Should().Be(daily.DailyWeekdays);
    }

    private static TodayDailiesWidgetSnapshot Snapshot(params DailyItem[] dailies) =>
        new(IsSignedIn: true, dailies);

    private static DailyItem Daily(string title, DateOnly start) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        DailyStartDate = start,
        DailyRepeat = DailyRepeatType.Daily,
        DailyRepeatInterval = 1
    };
}
