using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    /// <summary>
    ///     Conflicts that the server won, newest first. Unlike the in-memory log, these
    ///     survive a reload and keep the losing device row so the user can restore it.
    /// </summary>
    public async Task<IReadOnlyList<BoardSyncConflict>> GetConflictJournalAsync(
        CancellationToken cancellationToken = default)
    {
        var userKey = await ResolveConflictUserKeyAsync(cancellationToken);
        return Conflicts.GetAll(userKey);
    }

    /// <summary>Queues the losing device row again, so the user's version wins the next sync.</summary>
    public async Task<bool> RestoreConflictVersionAsync(Guid conflictId, CancellationToken cancellationToken = default)
    {
        if (conflictId == Guid.Empty)
        {
            return false;
        }

        var userKey = await ResolveConflictUserKeyAsync(cancellationToken);
        var losing = Conflicts.FindLosingItem(userKey, conflictId);
        if (losing is null || string.IsNullOrWhiteSpace(userKey))
        {
            return false;
        }

        var restored = losing switch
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

        Conflicts.RemoveConflict(userKey, conflictId);
        return true;
    }

    public async Task ClearConflictJournalAsync(CancellationToken cancellationToken = default)
    {
        var userKey = await ResolveConflictUserKeyAsync(cancellationToken);
        Conflicts.Clear(userKey);
    }

    private async Task<string?> ResolveConflictUserKeyAsync(CancellationToken cancellationToken)
    {
        var userKey = await ResolveAuthedUserKeyAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(userKey))
        {
            userKey = (await store.GetMetaAsync(cancellationToken)).BoundUserKey;
        }

        return userKey;
    }

    /// <summary>Records one resolution in memory and, when a device version was lost, on disk.</summary>
    private void RecordConflict(
        string userKey,
        BoardLocalRow? localRow,
        BoardItem serverItem,
        string title,
        BoardSyncConflictOutcome outcome,
        string changedFields) =>
        Conflicts.Record(userKey, localRow, serverItem, title, outcome, changedFields);
}
