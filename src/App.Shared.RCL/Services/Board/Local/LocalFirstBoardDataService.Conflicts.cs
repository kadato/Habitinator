using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    private const int MaxPersistedConflicts = 20;
    private const string ConflictJournalKeyPrefix = "habitinator.board.conflicts.";

    /// <summary>
    ///     Conflicts that the server won, newest first. Unlike the in-memory log, these
    ///     survive a reload and keep the losing device row so the user can restore it.
    /// </summary>
    public async Task<IReadOnlyList<BoardSyncConflict>> GetConflictJournalAsync(
        CancellationToken cancellationToken = default)
    {
        var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey))
        {
            userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
        }

        var settings = services.GetService<ILocalSettingsStore>();
        if (string.IsNullOrWhiteSpace(userKey) || settings is null)
        {
            return syncStatus.GetRecentConflicts();
        }

        var journal = ReadConflictJournal(settings, userKey);
        var journalIds = journal.Select(conflict => conflict.ConflictId).ToHashSet();

        // The in-memory queue also holds informational resolutions that are not worth
        // persisting, for example an identical copy on both sides. Keep those in the
        // live view without duplicating the persisted entries.
        var liveOnly = syncStatus.GetRecentConflicts()
            .Where(conflict => conflict.ConflictId == Guid.Empty || !journalIds.Contains(conflict.ConflictId));
        return journal
            .Concat(liveOnly)
            .OrderByDescending(conflict => conflict.OccurredAtUtc)
            .Take(MaxPersistedConflicts)
            .ToList();
    }

    /// <summary>Queues the losing device row again, so the user's version wins the next sync.</summary>
    public async Task<bool> RestoreConflictVersionAsync(Guid conflictId, CancellationToken cancellationToken = default)
    {
        if (conflictId == Guid.Empty)
        {
            return false;
        }

        var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey))
        {
            userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
        }

        var settings = services.GetService<ILocalSettingsStore>();
        if (string.IsNullOrWhiteSpace(userKey) || settings is null)
        {
            return false;
        }

        var journal = ReadConflictJournal(settings, userKey);
        var conflict = journal.FirstOrDefault(c => c.ConflictId == conflictId);
        if (conflict?.LosingItem is null)
        {
            return false;
        }

        var restored = conflict.LosingItem.Item switch
        {
            HabitItem habit => await UpdateHabitAsync(habit.Id, UpdateHabitArgs.From(habit), cancellationToken) is not null,
            DailyItem daily => await UpdateDailyAsync(daily.Id, UpdateDailyArgs.From(daily), cancellationToken) is not null,
            TodoItem todo => await UpdateTodoAsync(todo.Id, UpdateTodoArgs.From(todo), cancellationToken) is not null,
            _ => false
        };
        if (!restored)
        {
            return false;
        }

        var remaining = journal.Where(c => c.ConflictId != conflictId).ToList();
        WriteConflictJournal(settings, userKey, remaining);
        syncStatus.RemoveConflict(conflictId);
        return true;
    }

    public async Task ClearConflictJournalAsync(CancellationToken cancellationToken = default)
    {
        var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey))
        {
            userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
        }

        if (string.IsNullOrWhiteSpace(userKey)
            || services.GetService<ILocalSettingsStore>() is not { } settings)
        {
            return;
        }

        WriteConflictJournal(settings, userKey, []);
        syncStatus.ClearConflicts();
    }

    /// <summary>Records one resolution in memory and, when a device version was lost, on disk.</summary>
    private void RecordConflict(
        string userKey,
        BoardLocalRow? localRow,
        BoardItem serverItem,
        string title,
        BoardSyncConflictOutcome outcome,
        string changedFields)
    {
        var conflict = new BoardSyncConflict(
            DateTimeOffset.UtcNow,
            serverItem.Id,
            title,
            outcome,
            changedFields,
            Guid.NewGuid(),
            localRow is null ? null : new BoardSyncItem(localRow.Section, localRow.ToModel()),
            new BoardSyncItem(serverItem.Section, serverItem));
        syncStatus.RecordConflict(conflict);

        if (conflict.LosingItem is null
            || services.GetService<ILocalSettingsStore>() is not { } settings)
        {
            return;
        }

        var journal = ReadConflictJournal(settings, userKey);
        journal.Add(conflict);
        if (journal.Count > MaxPersistedConflicts)
        {
            journal.RemoveRange(0, journal.Count - MaxPersistedConflicts);
        }

        WriteConflictJournal(settings, userKey, journal);
    }

    private static List<BoardSyncConflict> ReadConflictJournal(ILocalSettingsStore settings, string userKey)
    {
        try
        {
            var raw = settings.Read(ConflictJournalKey(userKey));
            if (string.IsNullOrWhiteSpace(raw))
            {
                return [];
            }

            return SharedJson.Deserialize<List<BoardSyncConflict>>(raw) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void WriteConflictJournal(
        ILocalSettingsStore settings,
        string userKey,
        List<BoardSyncConflict> journal)
    {
        try
        {
            settings.Write(ConflictJournalKey(userKey), SharedJson.Serialize(journal));
        }
        catch
        {
            // The in-memory conflict log still works when the local store refuses a write.
        }
    }

    private static string ConflictJournalKey(string userKey) => ConflictJournalKeyPrefix + userKey;
}
