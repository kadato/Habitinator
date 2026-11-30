using System.Text.Json.Serialization;

namespace App.Shared.RCL.Models;

/// <summary>A changed item together with the section it belongs to.</summary>
[JsonConverter(typeof(BoardSyncItemJsonConverter))]
public sealed record BoardSyncItem(BoardSection Section, BoardItem Item);

/// <summary>Incremental board changes since <see cref="NextCursor"/>, the exclusive watermark from prior pull.</summary>
public sealed record BoardSyncDelta(
    IReadOnlyList<BoardSyncItem> Items,
    IReadOnlyList<Guid> DeletedItemIds,
    string NextCursor,
    int ProtocolVersion = BoardProtocolVersion.Current);
