namespace App.Shared.RCL.Services;

/// <summary>A change that can still be undone or redone, as shown in the history dialog.</summary>
public sealed record UndoHistoryEntry(Guid Id, string Description);
