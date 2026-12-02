using App.Shared.RCL.Models;

namespace App.Shared.RCL.Components.Dialogs;

public enum BulkTagMode
{
    Add,
    Remove
}

/// <summary>Tags the user chose for the selection, plus whether they are added or removed.</summary>
public sealed record BulkTagChoice(BulkTagMode Mode, IReadOnlyList<string> Tags);

/// <summary>A new due date for the selection. A null date clears it.</summary>
public sealed record BulkDueDateChoice(DateOnly? DueDate);

/// <summary>The section the user chose for the selection.</summary>
public sealed record BulkMoveChoice(BoardSection TargetSection);
