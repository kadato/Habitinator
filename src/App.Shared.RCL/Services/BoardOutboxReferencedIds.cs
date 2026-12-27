using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>Item ids touched by pending outbox operations. For merge, do not apply remote upsert/delete for these ids.</summary>
public static class BoardOutboxReferencedIds
{
    public static HashSet<Guid> CollectFromPayloads(IEnumerable<(BoardOutboxOperationKind Kind, string PayloadJson)> rows) =>
        rows.Select(r => ExtractItemId(r.Kind, r.PayloadJson))
            .Where(id => id.HasValue)
            .Select(id => id.GetValueOrDefault())
            .ToHashSet();

    /// <summary>Whether one pending operation payload references the given item id.</summary>
    public static bool ReferencesItem(BoardOutboxOperationKind kind, string payloadJson, Guid itemId) =>
        ExtractItemId(kind, payloadJson) == itemId;

    /// <summary>Item id referenced by one outbox payload, or null when the kind carries no item id.</summary>
    public static Guid? ExtractItemId(BoardOutboxOperationKind kind, string json)
    {
        return kind switch
        {
            BoardOutboxOperationKind.Create => SharedJson.Deserialize<CreateOutboxPayload>(json)?.ClientItemId,
            BoardOutboxOperationKind.Rename => SharedJson.Deserialize<RenameOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.Delete or BoardOutboxOperationKind.Toggle or BoardOutboxOperationKind.Archive or BoardOutboxOperationKind.Unarchive => SharedJson.Deserialize<SectionItemOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.CompleteDailyForDate => SharedJson.Deserialize<CompleteDailyOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.SkipDailyForDate => SharedJson.Deserialize<SkipDailyOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.PostponeDaily => SharedJson.Deserialize<PostponeDailyOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.Move => SharedJson.Deserialize<MoveOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.HabitIncrement or BoardOutboxOperationKind.HabitDecrement => SharedJson.Deserialize<ItemIdOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.UpdateHabit => SharedJson.Deserialize<UpdateHabitOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.UpdateTodo => SharedJson.Deserialize<UpdateTodoOutboxPayload>(json)?.ItemId,
            BoardOutboxOperationKind.UpdateDaily => SharedJson.Deserialize<UpdateDailyOutboxPayload>(json)?.ItemId,
            _ => null
        };
    }
}
