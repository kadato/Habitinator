using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.Tests;

public class DailyReminderActionHandlerTests
{
    private static readonly DateOnly Today = new(2026, 4, 1);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    [Fact]
    public async Task ApplyAsync_CompletesTodaysOccurrenceThroughTheTogglePath()
    {
        var board = Substitute.For<IBoardMutationService>();
        var id = Guid.NewGuid();
        var daily = new DailyItem { Id = id, Title = "Morning run", DailyLastCompletedOn = Today };
        board.CompleteDailyAsync(id, Arg.Any<CancellationToken>()).Returns(daily);
        var payload = SharedJson.Serialize(new DailyReminderActionPayload(id, Today));

        var outcome = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Complete,
            payload,
            Today,
            board);

        outcome.Should().Be(DailyReminderActionOutcome.Applied);
        await board.Received(1).CompleteDailyAsync(id, Arg.Any<CancellationToken>());
        await board.DidNotReceive().CompleteDailyForDateAsync(
            Arg.Any<Guid>(),
            Arg.Any<DateOnly>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyAsync_BackfillsTheDayTheNotificationNames()
    {
        var board = Substitute.For<IBoardMutationService>();
        var id = Guid.NewGuid();
        var daily = new DailyItem { Id = id, Title = "Morning run", DailyLastCompletedOn = Yesterday };
        board.CompleteDailyForDateAsync(id, Yesterday, Arg.Any<CancellationToken>()).Returns(daily);
        var payload = SharedJson.Serialize(new DailyReminderActionPayload(id, Yesterday));

        var outcome = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Complete,
            payload,
            Today,
            board);

        outcome.Should().Be(DailyReminderActionOutcome.Applied);
        await board.Received(1).CompleteDailyForDateAsync(id, Yesterday, Arg.Any<CancellationToken>());
        await board.DidNotReceive().CompleteDailyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyAsync_SkipsTheTargetedDaily()
    {
        var board = Substitute.For<IBoardMutationService>();
        var id = Guid.NewGuid();
        var daily = new DailyItem { Id = id, Title = "Morning run", DailySkippedOn = Today };
        board.SkipDailyForDateAsync(id, Today, Arg.Any<CancellationToken>()).Returns(daily);
        var payload = SharedJson.Serialize(new DailyReminderActionPayload(id, Today));

        var outcome = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Skip,
            payload,
            Today,
            board);

        outcome.Should().Be(DailyReminderActionOutcome.Applied);
        await board.Received(1).SkipDailyForDateAsync(id, Today, Arg.Any<CancellationToken>());
        await board.DidNotReceive().CompleteDailyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyAsync_ReportsWhenTheDailyNoLongerApplies()
    {
        var board = Substitute.For<IBoardMutationService>();
        var id = Guid.NewGuid();
        board.CompleteDailyAsync(id, Arg.Any<CancellationToken>()).Returns((DailyItem?)null);
        var payload = SharedJson.Serialize(new DailyReminderActionPayload(id, Today));

        var outcome = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Complete,
            payload,
            Today,
            board);

        outcome.Should().Be(DailyReminderActionOutcome.NoLongerApplies);
    }

    [Fact]
    public async Task ApplyAsync_IgnoresOtherActions()
    {
        var board = Substitute.For<IBoardMutationService>();
        var payload = SharedJson.Serialize(new DailyReminderActionPayload(Guid.NewGuid(), Today));

        var outcome = await DailyReminderActionHandler.ApplyAsync(99, payload, Today, board);

        outcome.Should().Be(DailyReminderActionOutcome.Ignored);
        await board.DidNotReceive().CompleteDailyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await board.DidNotReceive().CompleteDailyForDateAsync(
            Arg.Any<Guid>(),
            Arg.Any<DateOnly>(),
            Arg.Any<CancellationToken>());
        await board.DidNotReceive().SkipDailyForDateAsync(
            Arg.Any<Guid>(),
            Arg.Any<DateOnly>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyAsync_RejectsMissingOrMalformedPayload()
    {
        var board = Substitute.For<IBoardMutationService>();

        var empty = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Complete,
            string.Empty,
            Today,
            board);
        var malformed = await DailyReminderActionHandler.ApplyAsync(
            DailyReminderActionIds.Skip,
            "not-json",
            Today,
            board);

        empty.Should().Be(DailyReminderActionOutcome.Invalid);
        malformed.Should().Be(DailyReminderActionOutcome.Invalid);
    }
}
