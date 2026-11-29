namespace App.Shared.RCL.Services.Board.Local;

public sealed record BoardLocalState(
    List<BoardLocalRow> Items,
    List<BoardOutboxEntry> Outbox,
    BoardStoreMeta Meta)
{
    public BoardLocalState()
        : this([], [], new BoardStoreMeta())
    {
    }
}

/// <summary>
///     Incremental write instructions for a persistent local store. A store applies only the
///     rows named here instead of rewriting its whole mirror. A replace flag clears the
///     collection first and writes every row in the matching list.
/// </summary>
public sealed record BoardLocalPersist(
    bool ClearAll,
    bool ReplaceItems,
    List<BoardLocalRow> Items,
    List<Guid> DeletedItemIds,
    bool ReplaceOutbox,
    List<BoardOutboxEntry> Outbox,
    List<Guid> DeletedOutboxIds,
    BoardStoreMeta? Meta);
