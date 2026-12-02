using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     One replayable step in a persisted undo entry. The item snapshots are the state before and
///     after the change, so the same record can reapply or revert the change without the original
///     in-memory closure.
/// </summary>
public sealed record UndoReplayRecord(
    Guid ItemId,
    BoardSection Section,
    BoardItem? Before,
    BoardItem? After);

/// <summary>A persisted undo entry. A batch holds one record per item it changed, in change order.</summary>
public sealed record UndoReplayGroup(
    string Description,
    IReadOnlyList<UndoReplayRecord> Records);
