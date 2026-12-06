using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Builds a personal export from the local mirror and activity log. It works offline
///     and includes changes the outbox has not sent yet, because the mirror already holds
///     the optimistic rows.
/// </summary>
public sealed class LocalUserDataExportService(
    IBoardReadService board,
    IActivityEventStore events,
    IUserPreferencesService preferences,
    INotificationSettingsService notifications,
    IUserDayService userDay)
{
    public async Task<UserDataExportDto> ExportAsync(CancellationToken cancellationToken = default)
    {
        await userDay.InitializeAsync(cancellationToken);

        var active = await board.GetSnapshotAsync(cancellationToken);
        var archived = await board.GetArchivedSnapshotAsync(cancellationToken);

        List<BoardSyncItem> items = [];
        Add(items, BoardSection.Habit, active.Habits);
        Add(items, BoardSection.Daily, active.Dailies);
        Add(items, BoardSection.Todo, active.Todos);
        Add(items, BoardSection.Habit, archived.Habits);
        Add(items, BoardSection.Daily, archived.Dailies);
        Add(items, BoardSection.Todo, archived.Todos);

        var eventRows = await events.GetAllAsync(cancellationToken);
        var userPreferences = await preferences.GetAsync(cancellationToken);
        var notificationSettings = await notifications.GetAsync(cancellationToken);

        return new UserDataExportDto(
            DateTimeOffset.UtcNow,
            items,
            eventRows,
            userPreferences,
            notificationSettings,
            userDay.Today);
    }

    private static void Add<TItem>(List<BoardSyncItem> target, BoardSection section, IReadOnlyList<TItem> rows)
        where TItem : BoardItem
    {
        foreach (var row in rows)
        {
            target.Add(new BoardSyncItem(section, row));
        }
    }
}
