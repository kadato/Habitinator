using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Board.Local;

/// <summary>
///     Field-level three-way merge for conflicting board edits. The outbox entry preserves
///     the baseline row before the local edit so non-overlapping fields from both sides survive.
/// </summary>
internal static class BoardOutboxMerge
{
    public sealed record MergeResult(BoardLocalRow Merged, bool KeptLocalField);

    public static BoardLocalRow? ParseBaseRow(BoardOutboxEntry? entry)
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

    public static bool IsUpdateOp(BoardOutboxOperationKind kind) =>
        kind is BoardOutboxOperationKind.UpdateHabit
            or BoardOutboxOperationKind.UpdateTodo
            or BoardOutboxOperationKind.UpdateDaily;

    public static bool IsFieldScopedOp(BoardOutboxOperationKind kind) =>
        kind is BoardOutboxOperationKind.Rename
            or BoardOutboxOperationKind.Archive
            or BoardOutboxOperationKind.Unarchive
            or BoardOutboxOperationKind.Move
            or BoardOutboxOperationKind.Toggle;

    public static bool ServerChangedTheOpField(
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

    public static MergeResult MergeUpdateRow(
        BoardOutboxOperationKind kind,
        BoardLocalRow baseRow,
        BoardLocalRow local,
        BoardLocalRow server,
        bool localWins)
    {
        var merged = server.Clone();
        var kept = false;

        kept |= Pick(merged, local, server, baseRow, row => (string?)row.Title, (row, value) => row.Title = value ?? string.Empty, localWins, TextEquals);
        kept |= Pick(merged, local, server, baseRow, row => row.Notes, (row, value) => row.Notes = value, localWins, TextEquals);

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
        kept |= Pick(merged, local, server, baseRow, row => row.SortOrder, (row, value) => row.SortOrder = value, localWins, NullableDoubleEquals);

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

    public static string BuildMergedUpdatePayload(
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

    public static bool NullableDoubleEquals(double? a, double? b)
    {
        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return Math.Abs(a.Value - b.Value) < 0.0001;
    }

    private static bool Pick<T>(
        BoardLocalRow target,
        BoardLocalRow local,
        BoardLocalRow server,
        BoardLocalRow baseRow,
        Func<BoardLocalRow, T> get,
        Action<BoardLocalRow, T> set,
        bool localWins,
        Func<T, T, bool>? equals = null)
    {
        equals ??= static (a, b) => EqualityComparer<T>.Default.Equals(a, b);
        var baseline = get(baseRow);
        var localValue = get(local);
        var serverValue = get(server);
        var localChanged = !equals(localValue, baseline);
        var serverChanged = !equals(serverValue, baseline);

        if (localChanged && (!serverChanged || localWins) && !equals(localValue, serverValue))
        {
            set(target, localValue);
            return true;
        }

        return false;
    }

    private static bool TextEquals(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.Ordinal);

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
