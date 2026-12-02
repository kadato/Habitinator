namespace App.Shared.RCL.Services;

public interface IUndoService
{
    bool CanUndo { get; }
    bool CanRedo { get; }
    bool IsUndoing { get; }
    string? LastActionDescription { get; }
    string? LastRedoDescription { get; }

    /// <summary>The pending changes, newest first.</summary>
    IReadOnlyList<UndoHistoryEntry> UndoHistory { get; }

    /// <summary>The undone changes that can be reapplied, newest first.</summary>
    IReadOnlyList<UndoHistoryEntry> RedoHistory { get; }

    Guid RegisterUndo(string description, Func<Task> undoFunc);

    /// <summary>
    ///     Registers an undo entry with conflict keys describing the state it touches. When an older
    ///     entry is undone out of order, newer entries with overlapping keys are undone first, so the
    ///     target's inverse never restores a value a newer change already replaced.
    /// </summary>
    Guid RegisterUndo(string description, Func<Task> undoFunc, IReadOnlyCollection<string> conflictKeys);

    /// <summary>
    ///     Registers an undo entry that can also be redone. The redo function must apply the change
    ///     again, so the history can move forward without a new user action.
    /// </summary>
    Guid RegisterUndo(string description, Func<Task> undoFunc, Func<Task> redoFunc, IReadOnlyCollection<string> conflictKeys);

    /// <summary>
    ///     Registers an undo entry that also survives a reload. The replay group holds the item
    ///     snapshots the history can reapply after the in-memory closures are gone.
    /// </summary>
    Guid RegisterUndo(string description, Func<Task> undoFunc, Func<Task> redoFunc, IReadOnlyCollection<string> conflictKeys, UndoReplayGroup replayGroup);

    /// <summary>
    ///     Gives the service a way to apply persisted replay records. The board service calls it
    ///     when it can reach the local store.
    /// </summary>
    void AttachReplayHandler(Func<UndoReplayRecord, bool, CancellationToken, Task<bool>> handler);

    IDisposable BeginBatch(string description);
    Task UndoAsync();
    Task UndoAsync(Guid actionId);
    Task RedoAsync();
    Task RedoAsync(Guid actionId);
    event EventHandler? OnStateChanged;
    event EventHandler? OnUndoPerformed;
    event EventHandler? OnRedoPerformed;
}
