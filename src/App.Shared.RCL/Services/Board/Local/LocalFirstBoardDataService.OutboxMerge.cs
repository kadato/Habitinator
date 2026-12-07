using App.Shared.RCL.Models;

using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>
///     Field-level merge for conflicting edits. The outbox entry keeps the row as it looked
///     before the local edit, which gives a three-way base. A field only the device changed
///     keeps the device value, a field only the server changed keeps the server value, and a
///     field both sides changed follows the later write.
/// </summary>
public sealed partial class LocalFirstBoardDataService
{
    private sealed record MergeResult(BoardLocalRow Merged, bool KeptLocalField);

    private static BoardLocalRow? ParseBaseRow(BoardOutboxEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.BaseItemJson))
        {
            return null;
        }

        try
        {
            return SharedJson.Deserialize<BoardLocalRow>(entry.BaseItemJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static bool IsUpdateOp(BoardOutboxOperationKind kind) =>
        kind is BoardOutboxOperationKind.UpdateHabit
            or BoardOutboxOperationKind.UpdateTodo
            or BoardOutboxOperationKind.UpdateDaily;

    private static bool IsFieldScopedOp(BoardOutboxOperationKind kind) =>
        kind is BoardOutboxOperationKind.Rename
            or BoardOutboxOperationKind.Archive
            or BoardOutboxOperationKind.Unarchive
            or BoardOutboxOperationKind.Move
            or BoardOutboxOperationKind.Toggle;

    /// <summary>
    ///     True when the server changed the same field the local operation targets. If it did
    ///     not, the local operation can be replayed on top of the server version without
    ///     overwriting anything the server changed.
    /// </summary>
    private static bool ServerChangedTheOpField(
        BoardOutboxOperationKind kind,
        BoardLocalRow baseRow,
        BoardLocalRow serverRow) =>
        kind switch
        {
            BoardOutboxOperationKind.Rename =>
                !string.Equals(baseRow.Title ?? string.Empty, serverRow.Title ?? string.Empty, StringComparison.Ordinal),
            BoardOutboxOperationKind.Archive or BoardOutboxOperationKind.Unarchive =>
                baseRow.IsArchived != serverRow.IsArchived,
            BoardOutboxOperationKind.Move => baseRow.Section != serverRow.Section,
            BoardOutboxOperationKind.Toggle => baseRow.IsCompleted != serverRow.IsCompleted,
            _ => true
        };

    private static MergeResult MergeUpdateRow(
        BoardOutboxOperationKind kind,
        BoardLocalRow baseRow,
        BoardLocalRow local,
        BoardLocalRow server,
        bool localWins)
    {
        var merged = server.Clone();
        var kept = false;

        kept |= PickText(merged, local, server, baseRow, row => row.Title, (row, value) => row.Title = value ?? string.Empty, localWins);
        kept |= PickText(merged, local, server, baseRow, row => row.Notes, (row, value) => row.Notes = value, localWins);

        var mergedTags = MergeTags(baseRow.Tags, local.Tags, server.Tags);
        if (!string.Equals(mergedTags ?? string.Empty, server.Tags ?? string.Empty, StringComparison.Ordinal))
        {
            merged.Tags = mergedTags;
            kept = true;
        }

        var mergedChecklist = MergeChecklistJson(
            baseRow.ChecklistJson,
            local.ChecklistJson,
            server.ChecklistJson,
            localWins);
        if (!string.Equals(mergedChecklist ?? string.Empty, server.ChecklistJson ?? string.Empty, StringComparison.Ordinal))
        {
            merged.ChecklistJson = mergedChecklist;
            kept = true;
        }

        kept |= Pick(merged, local, server, baseRow, row => row.Priority, (row, value) => row.Priority = value, localWins);
        kept |= PickSortOrder(merged, local, server, baseRow, localWins);

        switch (kind)
        {
            case BoardOutboxOperationKind.UpdateHabit:
                kept |= Pick(merged, local, server, baseRow, row => row.TrackPlus, (row, value) => row.TrackPlus = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TrackMinus, (row, value) => row.TrackMinus = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.ResetPeriod, (row, value) => row.ResetPeriod = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.Counter, (row, value) => row.Counter = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.NegativeCounter, (row, value) => row.NegativeCounter = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TargetCount, (row, value) => row.TargetCount = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.HabitWeekdays, (row, value) => row.HabitWeekdays = HabitSchedule.Normalize(value), localWins);
                break;
            case BoardOutboxOperationKind.UpdateTodo:
                kept |= Pick(merged, local, server, baseRow, row => row.TodoDueDate, (row, value) => row.TodoDueDate = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TodoRepeat, (row, value) => row.TodoRepeat = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TodoRepeatInterval, (row, value) => row.TodoRepeatInterval = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TodoRepeatEndDate, (row, value) => row.TodoRepeatEndDate = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.TodoRepeatAnchorDay, (row, value) => row.TodoRepeatAnchorDay = value, localWins);
                break;
            case BoardOutboxOperationKind.UpdateDaily:
                kept |= Pick(merged, local, server, baseRow, row => row.DailyStartDate, (row, value) => row.DailyStartDate = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.DailyRepeat, (row, value) => row.DailyRepeat = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.DailyRepeatInterval, (row, value) => row.DailyRepeatInterval = value, localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.DailyWeekdays, (row, value) => row.DailyWeekdays = DailyWeekdays.Normalize(value), localWins);
                kept |= Pick(merged, local, server, baseRow, row => row.Counter, (row, value) => row.Counter = value, localWins);
                break;
        }

        return new MergeResult(merged, kept);
    }

    private static bool Pick<T>(
        BoardLocalRow target,
        BoardLocalRow local,
        BoardLocalRow server,
        BoardLocalRow baseRow,
        Func<BoardLocalRow, T> get,
        Action<BoardLocalRow, T> set,
        bool localWins)
    {
        var baseline = get(baseRow);
        var localValue = get(local);
        var serverValue = get(server);
        var localChanged = !EqualityComparer<T>.Default.Equals(localValue, baseline);
        var serverChanged = !EqualityComparer<T>.Default.Equals(serverValue, baseline);

        if (localChanged && (!serverChanged || localWins))
        {
            set(target, localValue);
            return true;
        }

        return false;
    }

    private static bool PickText(
        BoardLocalRow target,
        BoardLocalRow local,
        BoardLocalRow server,
        BoardLocalRow baseRow,
        Func<BoardLocalRow, string?> get,
        Action<BoardLocalRow, string?> set,
        bool localWins)
    {
        var baseline = get(baseRow) ?? string.Empty;
        var localValue = get(local) ?? string.Empty;
        var serverValue = get(server) ?? string.Empty;
        var localChanged = !string.Equals(localValue, baseline, StringComparison.Ordinal);
        var serverChanged = !string.Equals(serverValue, baseline, StringComparison.Ordinal);

        if (localChanged && (!serverChanged || localWins))
        {
            set(target, get(local));
            return true;
        }

        return false;
    }

    private static bool PickSortOrder(
        BoardLocalRow target,
        BoardLocalRow local,
        BoardLocalRow server,
        BoardLocalRow baseRow,
        bool localWins)
    {
        var baseline = baseRow.SortOrder;
        var localValue = local.SortOrder;
        var serverValue = server.SortOrder;
        var localChanged = !NullableDoubleEquals(localValue, baseline);
        var serverChanged = !NullableDoubleEquals(serverValue, baseline);

        if (localChanged && (!serverChanged || localWins))
        {
            target.SortOrder = localValue;
            return true;
        }

        return false;
    }

    /// <summary>Rebuilds a full update payload from the merged row and the server version.</summary>
    private static string BuildMergedUpdatePayload(
        BoardOutboxOperationKind kind,
        BoardLocalRow row,
        DateTimeOffset? expectedVersion)
    {
        object payload = kind switch
        {
            BoardOutboxOperationKind.UpdateHabit => new UpdateHabitOutboxPayload(
                row.Id,
                row.Title,
                row.Notes,
                row.Tags,
                row.TrackPlus,
                row.TrackMinus,
                row.ResetPeriod,
                row.Counter,
                row.NegativeCounter,
                row.ChecklistJson,
                expectedVersion,
                row.SortOrder,
                row.TargetCount,
                row.HabitWeekdays,
                row.Priority),
            BoardOutboxOperationKind.UpdateTodo => new UpdateTodoOutboxPayload(
                row.Id,
                row.Title,
                row.Notes,
                row.Tags,
                row.ChecklistJson,
                row.TodoDueDate,
                expectedVersion,
                row.SortOrder,
                row.TodoRepeat,
                row.TodoRepeatInterval,
                row.TodoRepeatEndDate,
                row.TodoRepeatAnchorDay,
                row.Priority),
            BoardOutboxOperationKind.UpdateDaily => new UpdateDailyOutboxPayload(
                row.Id,
                row.Title,
                row.Notes,
                row.Tags,
                row.DailyStartDate,
                row.DailyRepeat,
                row.DailyRepeatInterval,
                row.ChecklistJson,
                row.Counter,
                expectedVersion,
                row.SortOrder,
                row.DailyWeekdays,
                row.Priority),
            _ => throw new InvalidOperationException($"Not an update operation: {kind}.")
        };

        return SharedJson.SerializeObject(payload);
    }

    /// <summary>
    ///     Sends the merged row on top of the server version, and updates the mirror so the
    ///     board does not flash the pre-merge values while the retry runs.
    /// </summary>
    private async Task ResolveConflictKeepMergedAsync(
        Guid operationId,
        BoardOutboxOperationKind kind,
        BoardItem serverItem,
        BoardLocalRow serverRow,
        BoardLocalRow mergedRow,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Conflict auto-resolved: merged the device and server fields.");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var opRow = await store.FindOutboxAsync(operationId, cancellationToken);
            if (opRow is not null)
            {
                opRow.PayloadJson = BuildMergedUpdatePayload(
                    kind,
                    mergedRow,
                    serverItem.ServerUpdatedAtUtc ?? DateTimeOffset.UtcNow);
                // The next comparison is against the same server version this merge used.
                opRow.BaseItemJson = SharedJson.Serialize(serverRow);
                opRow.AttemptCount++;
                opRow.LastAttemptUtc = DateTime.UtcNow;
                opRow.LastError = "409 Conflict. Merged with the server version.";
                await store.UpdateOutboxAsync(opRow, cancellationToken);
            }

            var localRow = await FindItemAnyUserAsync(serverItem.Id, cancellationToken);
            if (localRow is not null)
            {
                var updated = mergedRow.Clone();
                updated.UserKey = localRow.UserKey;
                await store.UpsertItemAsync(updated, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }

        _cachedSnapshot = null;
        RequestSyncSoon();
    }

    /// <summary>
    ///     Three-way set merge for comma-separated tags. A tag added on one side survives
    ///     when the other side did not remove it, so two devices adding different tags keep
    ///     both. Order follows the device list, then the server's additions.
    /// </summary>
    private static string? MergeTags(string? baseRaw, string? localRaw, string? serverRaw)
    {
        List<string> local = [.. BoardTagUtil.ParseTags(localRaw)];
        List<string> server = [.. BoardTagUtil.ParseTags(serverRaw)];
        List<string> baseTags = [.. BoardTagUtil.ParseTags(baseRaw)];

        var baseSet = new HashSet<string>(baseTags, StringComparer.OrdinalIgnoreCase);
        var localSet = new HashSet<string>(local, StringComparer.OrdinalIgnoreCase);
        var serverSet = new HashSet<string>(server, StringComparer.OrdinalIgnoreCase);

        bool Keep(string tag)
        {
            var inBase = baseSet.Contains(tag);
            var inLocal = localSet.Contains(tag);
            var inServer = serverSet.Contains(tag);

            // A side that did not change the tag cannot decide it. When both sides
            // changed the same tag they changed it in the same direction, because a
            // tag is either present or absent.
            if (inLocal != inBase)
            {
                return inLocal;
            }

            return inServer != inBase ? inServer : inLocal;
        }

        var merged = new List<string>(local.Count + server.Count + baseTags.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in local.Concat(server).Concat(baseTags).Where(Keep).Where(seen.Add))
        {
            merged.Add(tag);
        }

        return merged.Count == 0 ? null : string.Join(",", merged);
    }

    /// <summary>
    ///     Three-way merge for checklist rows. Rows are matched by their stable ids, so one
    ///     device checking item A and another checking item B keeps both checks. A row one
    ///     side deleted stays deleted unless the other side edited it and its write is newer.
    /// </summary>
    private static string? MergeChecklistJson(
        string? baseRaw,
        string? localRaw,
        string? serverRaw,
        bool localWins)
    {
        var baseItems = DailyChecklistJson.Parse(baseRaw).ToDictionary(item => item.Id);
        List<DailyChecklistItem> local = [.. DailyChecklistJson.Parse(localRaw)];
        List<DailyChecklistItem> server = [.. DailyChecklistJson.Parse(serverRaw)];
        var localById = local.ToDictionary(item => item.Id);
        var serverById = server.ToDictionary(item => item.Id);

        var merged = new List<DailyChecklistItem>(local.Count + server.Count);
#pragma warning disable S3267 // DistinctBy keeps the first spelling and the loop needs the item, not only its id.
        foreach (var item in local.Concat(server).DistinctBy(item => item.Id))
#pragma warning restore S3267
        {
            baseItems.TryGetValue(item.Id, out var baseItem);
            var localItem = localById.GetValueOrDefault(item.Id);
            var serverItem = serverById.GetValueOrDefault(item.Id);
            var result = MergeChecklistItem(baseItem, localItem, serverItem, localWins);
            if (result is not null)
            {
                merged.Add(result);
            }
        }

        return DailyChecklistJson.Serialize(merged);
    }

    private static DailyChecklistItem? MergeChecklistItem(
        DailyChecklistItem? baseItem,
        DailyChecklistItem? localItem,
        DailyChecklistItem? serverItem,
        bool localWins)
    {
        if (localItem is null)
        {
            return MergeDeviceDeletedItem(baseItem, serverItem, localWins);
        }

        if (serverItem is null)
        {
            return MergeServerDeletedItem(baseItem, localItem, localWins);
        }

        if (baseItem is null)
        {
            return localWins ? localItem : serverItem;
        }

        if (localItem == baseItem)
        {
            return serverItem;
        }

        if (serverItem == baseItem)
        {
            return localItem;
        }

        var text = MergeValue(baseItem.Text, localItem.Text, serverItem.Text, localWins);
        var isDone = MergeValue(baseItem.IsDone, localItem.IsDone, serverItem.IsDone, localWins);
        var doneOn = isDone
            ? MergeValue(baseItem.DoneOn, localItem.DoneOn, serverItem.DoneOn, localWins)
            : null;
        return new DailyChecklistItem(localItem.Id, text, isDone, doneOn);
    }

    private static DailyChecklistItem? MergeDeviceDeletedItem(
        DailyChecklistItem? baseItem,
        DailyChecklistItem? serverItem,
        bool localWins)
    {
        if (serverItem is null)
        {
            return null;
        }

        // The device removed the row. The removal wins when the server did not
        // touch it, or when the device write is the later one.
        if (baseItem is null)
        {
            return serverItem;
        }

        if (serverItem == baseItem)
        {
            return null;
        }

        return localWins ? null : serverItem;
    }

    private static DailyChecklistItem? MergeServerDeletedItem(
        DailyChecklistItem? baseItem,
        DailyChecklistItem? localItem,
        bool localWins)
    {
        // The server removed the row. Keep it only when the device changed it
        // and its write is the later one.
        if (baseItem is null)
        {
            return localItem;
        }

        if (localItem == baseItem)
        {
            return null;
        }

        return localWins ? localItem : null;
    }

    private static T MergeValue<T>(T baseValue, T localValue, T serverValue, bool localWins)
    {
        var comparer = EqualityComparer<T>.Default;
        if (comparer.Equals(localValue, baseValue))
        {
            return serverValue;
        }

        if (comparer.Equals(serverValue, baseValue))
        {
            return localValue;
        }

        return localWins ? localValue : serverValue;
    }
}
