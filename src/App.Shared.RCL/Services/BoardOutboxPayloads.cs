using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public static class BoardOutboxJson
{
    /// <summary>Shared API JSON options used to serialize outbox payloads.</summary>
    public static JsonSerializerOptions Options => JsonDefaults.Api;
}

internal interface IOutboxItemIdPayload
{
    Guid ItemId { get; }
}

public sealed record CreateOutboxPayload(BoardSection Section, string Title, Guid ClientItemId);

public sealed record RenameOutboxPayload(
    BoardSection Section,
    Guid ItemId,
    string Title,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record SectionItemOutboxPayload(
    BoardSection Section,
    Guid ItemId,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record CompleteDailyOutboxPayload(
    Guid ItemId,
    DateOnly CompletedOn,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record SkipDailyOutboxPayload(
    Guid ItemId,
    DateOnly SkippedOn,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record PostponeDailyOutboxPayload(
    Guid ItemId,
    DateOnly Until,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record ItemIdOutboxPayload(Guid ItemId, DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

/// <summary>Converts an item to another section. The source section keys the server route.</summary>
public sealed record MoveOutboxPayload(
    BoardSection Section,
    BoardSection TargetSection,
    Guid ItemId,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null) : IOutboxItemIdPayload;

public sealed record UpdateHabitOutboxPayload(
    Guid ItemId,
    string Title,
    string? Notes,
    string? Tags,
    bool TrackPlus,
    bool TrackMinus,
    HabitResetPeriod ResetPeriod,
    int Counter,
    int NegativeCounter,
    string? ChecklistJson,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null,
    double? SortOrder = null,
    int? TargetCount = null,
    int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None) : IOutboxItemIdPayload;

public sealed record UpdateTodoOutboxPayload(
    Guid ItemId,
    string Title,
    string? Notes,
    string? Tags,
    string? ChecklistJson,
    DateOnly? DueDate,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null,
    double? SortOrder = null,
    TodoRepeatType Repeat = TodoRepeatType.None,
    int RepeatInterval = 1,
    DateOnly? RepeatEndDate = null,
    int? RepeatAnchorDay = null,
    BoardPriority Priority = BoardPriority.None) : IOutboxItemIdPayload;

public sealed record UpdateDailyOutboxPayload(
    Guid ItemId,
    string Title,
    string? Notes,
    string? Tags,
    DateOnly? StartDate,
    DailyRepeatType Repeat,
    int RepeatInterval,
    string? ChecklistJson,
    int Counter,
    DateTimeOffset? ExpectedServerUpdatedAtUtc = null,
    double? SortOrder = null,
    int Weekdays = 0,
    BoardPriority Priority = BoardPriority.None,
    bool RestoreOccurrenceState = false,
    DateOnly? PostponedUntil = null,
    DateOnly? PostponedFrom = null,
    DateOnly? SkippedOn = null) : IOutboxItemIdPayload;

public static class BoardOutboxPayloadMapper
{
    /// <summary>Rewrite payload JSON after a create is acknowledged with a new server id.</summary>
    public static string RemapClientToServerId(
        BoardOutboxOperationKind kind,
        string payloadJson,
        Guid clientId,
        Guid serverId)
    {
        if (clientId == serverId)
        {
            return payloadJson;
        }

        return RemapPayload(
            kind,
            payloadJson,
            id => MapId(id, clientId, serverId),
            version => version);
    }

    /// <summary>Rewrite payload JSON to update the ExpectedServerUpdatedAtUtc timestamp.</summary>
    public static string RemapExpectedVersion(
        BoardOutboxOperationKind kind,
        string payloadJson,
        DateTimeOffset newVersion)
    {
        return RemapPayload(kind, payloadJson, id => id, _ => newVersion);
    }

    private static Guid MapId(Guid id, Guid clientId, Guid serverId) => id == clientId ? serverId : id;

    private static string RemapPayload(
        BoardOutboxOperationKind kind,
        string payloadJson,
        Func<Guid, Guid> mapId,
        Func<DateTimeOffset?, DateTimeOffset?> mapVersion)
    {
        return kind switch
        {
            BoardOutboxOperationKind.Create => payloadJson,
            BoardOutboxOperationKind.Rename => RemapPayload(payloadJson, (RenameOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<RenameOutboxPayload>()),
            BoardOutboxOperationKind.Delete or BoardOutboxOperationKind.Toggle or BoardOutboxOperationKind.Archive or BoardOutboxOperationKind.Unarchive => RemapPayload(payloadJson, (SectionItemOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<SectionItemOutboxPayload>()),
            BoardOutboxOperationKind.CompleteDailyForDate => RemapPayload(payloadJson, (CompleteDailyOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<CompleteDailyOutboxPayload>()),
            BoardOutboxOperationKind.SkipDailyForDate => RemapPayload(payloadJson, (SkipDailyOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<SkipDailyOutboxPayload>()),
            BoardOutboxOperationKind.PostponeDaily => RemapPayload(payloadJson, (PostponeDailyOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<PostponeDailyOutboxPayload>()),
            BoardOutboxOperationKind.Move => RemapPayload(payloadJson, (MoveOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<MoveOutboxPayload>()),
            BoardOutboxOperationKind.HabitIncrement or BoardOutboxOperationKind.HabitDecrement => RemapPayload(payloadJson, (ItemIdOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<ItemIdOutboxPayload>()),
            BoardOutboxOperationKind.UpdateHabit => RemapPayload(payloadJson, (UpdateHabitOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<UpdateHabitOutboxPayload>()),
            BoardOutboxOperationKind.UpdateTodo => RemapPayload(payloadJson, (UpdateTodoOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<UpdateTodoOutboxPayload>()),
            BoardOutboxOperationKind.UpdateDaily => RemapPayload(payloadJson, (UpdateDailyOutboxPayload p) => p with { ItemId = mapId(p.ItemId), ExpectedServerUpdatedAtUtc = mapVersion(p.ExpectedServerUpdatedAtUtc) }, SharedJson.Info<UpdateDailyOutboxPayload>()),
            _ => payloadJson
        };
    }

    private static string RemapPayload<T>(string json, Func<T, T> transform, JsonTypeInfo<T> jsonTypeInfo)
        where T : class, IOutboxItemIdPayload
    {
        var payload = JsonSerializer.Deserialize(json, jsonTypeInfo);
        var updated = payload is null ? null : transform(payload);
        return updated is null ? "null" : JsonSerializer.Serialize(updated, jsonTypeInfo);
    }
}
