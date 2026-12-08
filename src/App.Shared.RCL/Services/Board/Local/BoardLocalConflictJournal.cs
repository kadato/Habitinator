using System.Text.Json;

using App.Shared.RCL.Models;

using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>
///     Persists sync conflicts that lost to the server so the user can inspect or restore them
///     even after a page reload.
/// </summary>
internal sealed class BoardLocalConflictJournal(IServiceProvider services, BoardSyncStatus syncStatus)
{
    private const int MaxPersistedConflicts = 20;
    private const string ConflictJournalKeyPrefix = "habitinator.board.conflicts.";

    public IReadOnlyList<BoardSyncConflict> GetAll(string? userKey)
    {
        var settings = services.GetService<ILocalSettingsStore>();
        if (string.IsNullOrWhiteSpace(userKey) || settings is null)
        {
            return syncStatus.GetRecentConflicts();
        }

        var journal = Read(settings, userKey);
        var journalIds = journal.Select(conflict => conflict.ConflictId).ToHashSet();
        var liveOnly = syncStatus.GetRecentConflicts()
            .Where(conflict => conflict.ConflictId == Guid.Empty || !journalIds.Contains(conflict.ConflictId));
        return journal
            .Concat(liveOnly)
            .OrderByDescending(conflict => conflict.OccurredAtUtc)
            .Take(MaxPersistedConflicts)
            .ToList();
    }

    public BoardItem? FindLosingItem(string? userKey, Guid conflictId)
    {
        if (conflictId == Guid.Empty || string.IsNullOrWhiteSpace(userKey))
        {
            return null;
        }

        var settings = services.GetService<ILocalSettingsStore>();
        if (settings is null)
        {
            return null;
        }

        return Read(settings, userKey)
            .FirstOrDefault(c => c.ConflictId == conflictId)
            ?.LosingItem?.Item;
    }

    public void RemoveConflict(string userKey, Guid conflictId)
    {
        var settings = services.GetService<ILocalSettingsStore>();
        if (settings is null)
        {
            return;
        }

        var remaining = Read(settings, userKey).Where(c => c.ConflictId != conflictId).ToList();
        Write(settings, userKey, remaining);
        syncStatus.RemoveConflict(conflictId);
    }

    public void Clear(string? userKey)
    {
        if (string.IsNullOrWhiteSpace(userKey) || services.GetService<ILocalSettingsStore>() is not { } settings)
        {
            return;
        }

        Write(settings, userKey, []);
        syncStatus.ClearConflicts();
    }

    public void Record(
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

        if (conflict.LosingItem is null || services.GetService<ILocalSettingsStore>() is not { } settings)
        {
            return;
        }

        var journal = Read(settings, userKey);
        journal.Add(conflict);
        if (journal.Count > MaxPersistedConflicts)
        {
            journal.RemoveRange(0, journal.Count - MaxPersistedConflicts);
        }

        Write(settings, userKey, journal);
    }

    private static List<BoardSyncConflict> Read(ILocalSettingsStore settings, string userKey)
    {
        try
        {
            var raw = settings.Read(ConflictJournalKeyPrefix + userKey);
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

    private static void Write(ILocalSettingsStore settings, string userKey, List<BoardSyncConflict> journal)
    {
        try
        {
            settings.Write(ConflictJournalKeyPrefix + userKey, SharedJson.Serialize(journal));
        }
        catch
        {
            // The in-memory conflict log still works when the local store refuses a write.
        }
    }
}
