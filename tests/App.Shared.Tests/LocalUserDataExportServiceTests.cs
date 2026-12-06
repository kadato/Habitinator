using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using FluentAssertions;

using NSubstitute;

namespace App.Shared.Tests;

public sealed class LocalUserDataExportServiceTests
{
    [Fact]
    public async Task ExportAsync_IncludesActiveArchivedItemsEventsAndSettings()
    {
        var habit = new HabitItem { Id = Guid.NewGuid(), Title = "Read" };
        var archivedHabit = new HabitItem { Id = Guid.NewGuid(), Title = "Old habit", IsArchived = true };
        var daily = new DailyItem { Id = Guid.NewGuid(), Title = "Water" };
        var todo = new TodoItem { Id = Guid.NewGuid(), Title = "File taxes" };
        var today = new DateOnly(2026, 8, 12);
        var activity = new UserActivityEventRecord(
            DateTimeOffset.UtcNow, ActivityEventType.HabitPlus, habit.Id, null, habit.Title);
        var preferences = UserPreferences.CreateDefault();
        var notifications = NotificationSettings.CreateDefault();

        var board = Substitute.For<IBoardReadService>();
        board.GetSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(new BoardSnapshot([habit], [daily], [todo]));
        board.GetArchivedSnapshotAsync(Arg.Any<CancellationToken>())
            .Returns(new BoardSnapshot([archivedHabit], [], []));

        var events = Substitute.For<IActivityEventStore>();
        events.GetAllAsync(Arg.Any<CancellationToken>()).Returns([activity]);

        var preferencesService = Substitute.For<IUserPreferencesService>();
        preferencesService.GetAsync(Arg.Any<CancellationToken>()).Returns(preferences);

        var notificationService = Substitute.For<INotificationSettingsService>();
        notificationService.GetAsync(Arg.Any<CancellationToken>()).Returns(notifications);

        var userDay = Substitute.For<IUserDayService>();
        userDay.Today.Returns(today);

        var service = new LocalUserDataExportService(
            board,
            events,
            preferencesService,
            notificationService,
            userDay);

        var export = await service.ExportAsync();

        export.Items.Should().HaveCount(4);
        export.Items.Should().Contain(x => x.Section == BoardSection.Habit && x.Item.Id == habit.Id);
        export.Items.Should().Contain(x => x.Section == BoardSection.Habit && x.Item.Id == archivedHabit.Id);
        export.Items.Should().Contain(x => x.Section == BoardSection.Daily && x.Item.Id == daily.Id);
        export.Items.Should().Contain(x => x.Section == BoardSection.Todo && x.Item.Id == todo.Id);
        export.Events.Should().ContainSingle().Which.Should().Be(activity);
        export.Preferences.Should().BeSameAs(preferences);
        export.NotificationSettings.Should().BeSameAs(notifications);
        export.ExportedForLocalDay.Should().Be(today);
    }
}
