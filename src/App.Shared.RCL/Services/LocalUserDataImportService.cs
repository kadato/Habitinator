using System.Text.Json;

using App.Shared.RCL.Services.Board.Local;

namespace App.Shared.RCL.Services;

/// <summary>
///     Restores a personal JSON export into the local stores without server calls.
///     Local-only mode uses this service.
/// </summary>
public sealed class LocalUserDataImportService(
    IBoardLocalStore boardStore,
    ICurrentUserKeyProvider users,
    LocalFirstBoardDataService board,
    IActivityEventStore events,
    IUserPreferencesService preferences,
    INotificationSettingsService notifications,
    RemoteBoardRefreshService refresh,
    IActivityStatisticsReader? statsReader = null) : IUserDataImportService
{
    public async Task<UserDataImportResult> ImportAsync(string json, CancellationToken cancellationToken = default)
    {
        UserDataExportDto? data;
        try
        {
            data = SharedJson.Deserialize<UserDataExportDto>(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(Loc.Dialogs["Not valid JSON."], ex);
        }

        if (UserDataImportValidator.Validate(data) is { } validationError)
        {
            throw new InvalidOperationException(validationError);
        }

        var validated = data!;
        var userKey = await users.GetUserKeyAsync(cancellationToken)
            ?? throw new InvalidOperationException(Loc.System["Sign in first, then try again."]);

        await boardStore.EnsureReadyAsync(cancellationToken);

        List<BoardLocalRow> rows = [.. validated.Items.Select(entry =>
            BoardLocalRow.FromModel(userKey, entry.Item, false))];

        await boardStore.ReplaceAllItemsAsync(userKey, rows, cursor: null, cancellationToken);
        await boardStore.ClearOutboxForUserAsync(userKey, cancellationToken);

        var meta = await boardStore.GetMetaAsync(cancellationToken);
        if (!string.Equals(meta.BoundUserKey, userKey, StringComparison.Ordinal))
        {
            meta.BoundUserKey = userKey;
            await boardStore.SetMetaAsync(meta, cancellationToken);
        }

        await boardStore.FlushAsync(cancellationToken);

        await events.ClearAsync(cancellationToken);
        foreach (var record in validated.Events)
        {
            await events.AppendAsync(record, cancellationToken);
        }

        var preferencesRestored = false;
        if (validated.Preferences is not null)
        {
            await preferences.SaveAsync(validated.Preferences, cancellationToken);
            preferencesRestored = true;
        }

        var notificationsRestored = false;
        if (validated.NotificationSettings is not null)
        {
            await notifications.SaveAsync(validated.NotificationSettings, cancellationToken);
            notificationsRestored = true;
        }

        board.InvalidateCache();
        statsReader?.InvalidateCache();
        await refresh.NotifyFromRemoteAsync(cancellationToken);

        return new UserDataImportResult(
            rows.Count,
            validated.Events.Count,
            preferencesRestored,
            notificationsRestored);
    }
}
