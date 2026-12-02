namespace App.Shared.RCL.Services;

/// <summary>
///     Stores the replayable undo entries for the signed-in user on this device. The entries are
///     local to the device. Another device has its own board history.
/// </summary>
public interface IUndoHistoryStore
{
    IReadOnlyList<UndoReplayGroup> Load();

    void Save(IReadOnlyList<UndoReplayGroup> groups);

    void Clear();
}
