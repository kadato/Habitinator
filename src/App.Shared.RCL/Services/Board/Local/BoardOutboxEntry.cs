using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

public sealed class BoardOutboxEntry
{
    public Guid OperationId { get; set; }

    public string UserKey { get; set; } = "";

    public BoardOutboxOperationKind Kind { get; set; }

    public string PayloadJson { get; set; } = "{}";

    /// <summary>
    ///     The row content before the local edit, as a <see cref="BoardLocalRow" /> JSON.
    ///     A conflict uses it as the common base for a field-level merge. Null on creates
    ///     and on entries queued by older builds.
    /// </summary>
    public string? BaseItemJson { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public int AttemptCount { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public string? LastError { get; set; }

    /// <summary>
    ///     True when the last failure looked temporary, for example a timeout, a
    ///     connection failure, or a 5xx. Transient failures still back off, but the
    ///     operation is never quarantined, so a server outage cannot block a user's edit.
    /// </summary>
    public bool LastFailureWasTransient { get; set; }
}

public sealed class BoardStoreMeta
{
    public string? BoundUserKey { get; set; }

    public string? LastSyncCursorUtc { get; set; }

    /// <summary>When the mirror was last fully replaced from a server snapshot. A missing value means the mirror never refreshed.</summary>
    public DateTimeOffset? LastFullMirrorUtc { get; set; }

    /// <summary>When the last sync pass made progress. Persisted so the indicator survives a reload.</summary>
    public DateTimeOffset? LastSyncedUtc { get; set; }
}
