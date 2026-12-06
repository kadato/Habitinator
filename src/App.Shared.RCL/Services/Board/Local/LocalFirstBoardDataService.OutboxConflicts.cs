using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    private static bool AreItemsContentEqual(BoardItem a, BoardItem b)
    {
        return (a, b) switch
        {
            (HabitItem habitA, HabitItem habitB) => HabitContentEquals(habitA, habitB),
            (DailyItem dailyA, DailyItem dailyB) => DailyContentEquals(dailyA, dailyB),
            (TodoItem todoA, TodoItem todoB) => TodoContentEquals(todoA, todoB),
            _ => false
        };
    }

    private static bool CommonContentEquals(BoardItem a, BoardItem b)
    {
        return string.Equals(a.Title, b.Title, StringComparison.Ordinal)
               && string.Equals(a.Notes ?? string.Empty, b.Notes ?? string.Empty, StringComparison.Ordinal)
               && string.Equals(a.Tags ?? string.Empty, b.Tags ?? string.Empty, StringComparison.Ordinal)
               && a.Priority == b.Priority
               && string.Equals(a.ChecklistJson ?? string.Empty, b.ChecklistJson ?? string.Empty, StringComparison.Ordinal)
               && NullableDoubleEquals(a.SortOrder, b.SortOrder)
               && a.IsArchived == b.IsArchived;
    }

    private static bool HabitContentEquals(HabitItem a, HabitItem b) =>
        CommonContentEquals(a, b)
        && a.Counter == b.Counter
        && a.ResetPeriod == b.ResetPeriod
        && a.HabitPeriodStart == b.HabitPeriodStart
        && a.TrackPlus == b.TrackPlus
        && a.TrackMinus == b.TrackMinus
        && a.NegativeCounter == b.NegativeCounter
        && a.TargetCount == b.TargetCount
        && HabitSchedule.Normalize(a.HabitWeekdays) == HabitSchedule.Normalize(b.HabitWeekdays);

    private static bool DailyContentEquals(DailyItem a, DailyItem b) =>
        CommonContentEquals(a, b)
        && a.IsCompleted == b.IsCompleted
        && a.Counter == b.Counter
        && a.DailyStartDate == b.DailyStartDate
        && a.DailyRepeat == b.DailyRepeat
        && a.DailyRepeatInterval == b.DailyRepeatInterval
        && a.DailyWeekdays == b.DailyWeekdays
        && a.DailyPostponedUntil == b.DailyPostponedUntil
        && a.DailyPostponedFrom == b.DailyPostponedFrom
        && a.DailyLastCompletedOn == b.DailyLastCompletedOn
        && a.DailySkippedOn == b.DailySkippedOn;

    private static bool TodoContentEquals(TodoItem a, TodoItem b) =>
        CommonContentEquals(a, b)
        && a.IsCompleted == b.IsCompleted
        && a.TodoDueDate == b.TodoDueDate;

    private static bool NullableDoubleEquals(double? a, double? b)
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

    private async Task<bool> HandleRemoteConflictAsync(
        Guid operationId,
        BoardRemoteConflictException ex,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Outbox operation {OperationId} encountered 409 Conflict. Attempting auto-resolution.", operationId);

        var serverItem = ex.ServerItem;
        if (serverItem is null)
        {
            logger.LogWarning("Conflict exception has no server item; dropping op.");
            await DropOutboxOperationAsync(operationId, cancellationToken);
            RequestSyncSoon();
            return false;
        }

        var today = await TodayAsync(cancellationToken);
        BoardItem? localItem = null;
        BoardLocalRow? localRow = null;
        var localTime = DateTimeOffset.MinValue;
        var opKind = (BoardOutboxOperationKind?)null;
        BoardOutboxEntry? opEntry = null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            localRow = await FindItemAnyUserAsync(serverItem.Id, cancellationToken);
            if (localRow is not null)
            {
                // Map the local row to the current day before comparing it with the server row.
                // The raw row can keep subtask checks from an earlier cycle until a pull rewrites it.
                localItem = BoardItemMapper.WithLocalDay(localRow.ToModel(), today);
            }

            opEntry = await store.FindOutboxAsync(operationId, cancellationToken);
            if (opEntry is not null)
            {
                localTime = new DateTimeOffset(opEntry.CreatedAtUtc, TimeSpan.Zero);
                opKind = opEntry.Kind;
            }
        }
        finally
        {
            _gate.Release();
        }

        if (localItem is null)
        {
            logger.LogWarning("Local item not found for conflict resolution; dropping op.");
            await DropOutboxOperationAsync(operationId, cancellationToken);
            RequestSyncSoon();
            return false;
        }

        if (AreItemsContentEqual(localItem, serverItem))
        {
            logger.LogInformation("Conflict detected but items are content-identical. Auto-resolving by keeping Server version silently.");
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.Identical,
                string.Empty));
            await ResolveConflictKeepServerAsync(operationId, serverItem, cancellationToken);
            return false;
        }

        if (opKind is BoardOutboxOperationKind.HabitIncrement
            or BoardOutboxOperationKind.HabitDecrement
            or BoardOutboxOperationKind.CompleteDailyForDate)
        {
            logger.LogInformation(
                "Conflict on additive op {Kind}: re-applying the local increment on top of the server version so both sides count.",
                opKind);
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.KeptDevice,
                "counter (merged)"));
            await ResolveConflictKeepMineAsync(operationId, serverItem, cancellationToken);
            return false;
        }

        var serverTime = serverItem.ServerUpdatedAtUtc ?? DateTimeOffset.MinValue;
        var localTimeInServerClock = localTime;
        if (ex.ServerTimeUtc is { } serverNow)
        {
            // The device clock may be skewed. Express the local edit in the server's clock
            // using the offset implied by the 409 response's Date header. Then the comparison
            // is between two readings of the same clock, not two unsynchronized ones.
            localTimeInServerClock = localTime + (serverNow - DateTimeOffset.UtcNow);
        }

        var localWins = localTimeInServerClock >= serverTime;
        var baseRow = ParseBaseRow(opEntry);
        var serverRow = localRow is null
            ? null
            : BoardLocalRow.FromModel(localRow.UserKey, serverItem, localRow.AwaitingServerCreate);

        // Full update payloads overwrite every field. Merge the fields instead, so an edit
        // the server made to a different field is not lost by the retry.
        if (opKind is { } updateKind
            && IsUpdateOp(updateKind)
            && baseRow is not null
            && localRow is not null
            && serverRow is not null)
        {
            var merge = MergeUpdateRow(updateKind, baseRow, localRow, serverRow, localWins);
            if (!merge.KeptLocalField)
            {
                logger.LogInformation(
                    "Conflict merge kept the server version: every device change was also made on the server.");
                syncStatus.RecordConflict(new BoardSyncConflict(
                    DateTimeOffset.UtcNow,
                    serverItem.Id,
                    localItem.Title,
                    BoardSyncConflictOutcome.KeptServer,
                    DescribeChangedFields(localItem, serverItem)));
                await ResolveConflictKeepServerAsync(operationId, serverItem, cancellationToken);
                return false;
            }

            logger.LogInformation("Conflict merge kept the device fields the server did not change.");
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.KeptDevice,
                string.Join(", ", DescribeChangedFields(merge.Merged.ToModel(), serverItem), "merged")));
            await ResolveConflictKeepMergedAsync(
                operationId,
                updateKind,
                serverItem,
                serverRow,
                merge.Merged,
                cancellationToken);
            return false;
        }

        // A scoped operation changes one field. If the server changed something else, replay
        // the local intent on top of the server version instead of dropping it.
        if (opKind is { } scopedKind
            && IsFieldScopedOp(scopedKind)
            && baseRow is not null
            && serverRow is not null
            && !ServerChangedTheOpField(scopedKind, baseRow, serverRow))
        {
            logger.LogInformation(
                "Conflict on {Kind}: the server changed other fields, so the device edit was replayed on top.",
                scopedKind);
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.KeptDevice,
                "merged"));
            await ResolveConflictKeepMineAsync(operationId, serverItem, cancellationToken);
            return false;
        }

        if (localWins)
        {
            logger.LogInformation(
                "Conflict auto-resolved via Last-Write-Wins: Keeping Device version (Local: {LocalTime} as {LocalInServerClock} >= Server: {ServerTime}).",
                localTime,
                localTimeInServerClock,
                serverTime);
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.KeptDevice,
                DescribeChangedFields(localItem, serverItem)));
            await ResolveConflictKeepMineAsync(operationId, serverItem, cancellationToken);
        }
        else
        {
            logger.LogInformation(
                "Conflict auto-resolved via Last-Write-Wins: Keeping Server version (Local: {LocalTime} as {LocalInServerClock} < Server: {ServerTime}).",
                localTime,
                localTimeInServerClock,
                serverTime);
            syncStatus.RecordConflict(new BoardSyncConflict(
                DateTimeOffset.UtcNow,
                serverItem.Id,
                localItem.Title,
                BoardSyncConflictOutcome.KeptServer,
                DescribeChangedFields(localItem, serverItem)));
            await ResolveConflictKeepServerAsync(operationId, serverItem, cancellationToken);
        }

        return false;
    }

    private static string DescribeChangedFields(BoardItem a, BoardItem b)
    {
        List<string> fields = [];
        if (!string.Equals(a.Title, b.Title, StringComparison.Ordinal))
        {
            fields.Add(Loc.System["title"]);
        }

        if (!string.Equals(a.Notes ?? string.Empty, b.Notes ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add(Loc.System["notes"]);
        }

        if (!string.Equals(a.Tags ?? string.Empty, b.Tags ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add(Loc.System["tags"]);
        }

        if (a.Priority != b.Priority)
        {
            fields.Add(Loc.System["priority"]);
        }

        if (!string.Equals(a.ChecklistJson ?? string.Empty, b.ChecklistJson ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add(Loc.System["checklist"]);
        }

        if (!NullableDoubleEquals(a.SortOrder, b.SortOrder))
        {
            fields.Add(Loc.System["order"]);
        }

        if (a.IsArchived != b.IsArchived)
        {
            fields.Add(Loc.System["archived"]);
        }

        switch (a)
        {
            case HabitItem habitA when b is HabitItem habitB:
                if (habitA.Counter != habitB.Counter || habitA.NegativeCounter != habitB.NegativeCounter)
                {
                    fields.Add(Loc.System["counter"]);
                }

                if (habitA.TrackPlus != habitB.TrackPlus || habitA.TrackMinus != habitB.TrackMinus)
                {
                    fields.Add(Loc.System["tracking"]);
                }

                if (habitA.ResetPeriod != habitB.ResetPeriod || habitA.HabitPeriodStart != habitB.HabitPeriodStart)
                {
                    fields.Add(Loc.System["reset schedule"]);
                }

                if (HabitSchedule.Normalize(habitA.HabitWeekdays) != HabitSchedule.Normalize(habitB.HabitWeekdays))
                {
                    fields.Add(Loc.System["weekday schedule"]);
                }

                if (habitA.TargetCount != habitB.TargetCount)
                {
                    fields.Add(Loc.System["goal"]);
                }

                break;
            case DailyItem dailyA when b is DailyItem dailyB:
                if (dailyA.IsCompleted != dailyB.IsCompleted || dailyA.Counter != dailyB.Counter)
                {
                    fields.Add(Loc.System["completed"]);
                }

                if (dailyA.DailyStartDate != dailyB.DailyStartDate
                    || dailyA.DailyRepeat != dailyB.DailyRepeat
                    || dailyA.DailyRepeatInterval != dailyB.DailyRepeatInterval
                    || dailyA.DailyWeekdays != dailyB.DailyWeekdays
                    || dailyA.DailyPostponedUntil != dailyB.DailyPostponedUntil
                    || dailyA.DailyPostponedFrom != dailyB.DailyPostponedFrom
                    || dailyA.DailyLastCompletedOn != dailyB.DailyLastCompletedOn
                    || dailyA.DailySkippedOn != dailyB.DailySkippedOn)
                {
                    fields.Add(Loc.System["daily schedule"]);
                }

                break;
            case TodoItem todoA when b is TodoItem todoB:
                if (todoA.IsCompleted != todoB.IsCompleted)
                {
                    fields.Add(Loc.System["completed"]);
                }

                if (todoA.TodoDueDate != todoB.TodoDueDate)
                {
                    fields.Add(Loc.System["due date"]);
                }

                break;
        }

        return string.Join(", ", fields);
    }

    private async Task<BoardLocalRow?> FindItemAnyUserAsync(Guid id, CancellationToken cancellationToken)
    {
        var userKey = await users.GetUserKeyAsync(cancellationToken);
        if (!string.IsNullOrEmpty(userKey))
        {
            var scoped = await store.FindItemAsync(userKey, id, cancellationToken);
            if (scoped is not null)
            {
                return scoped;
            }
        }

        var meta = await store.GetMetaAsync(cancellationToken);
        if (!string.IsNullOrEmpty(meta.BoundUserKey) && meta.BoundUserKey != userKey)
        {
            return await store.FindItemAsync(meta.BoundUserKey, id, cancellationToken);
        }

        return null;
    }

    private async Task ResolveConflictKeepMineAsync(Guid operationId, BoardItem serverItem, CancellationToken cancellationToken)
    {
        logger.LogInformation("Conflict auto-resolved: keeping the device version.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var opRow = await store.FindOutboxAsync(operationId, cancellationToken);
            if (opRow is not null)
            {
                opRow.PayloadJson = BoardOutboxPayloadMapper.RemapExpectedVersion(
                    opRow.Kind,
                    opRow.PayloadJson,
                    serverItem.ServerUpdatedAtUtc ?? DateTimeOffset.UtcNow);
                // Record the attempt so backoff spaces retries instead of hot-looping.
                opRow.AttemptCount++;
                opRow.LastAttemptUtc = DateTime.UtcNow;
                opRow.LastError = "409 Conflict. Remapped onto the server version.";
                await store.UpdateOutboxAsync(opRow, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }

        RequestSyncSoon();
    }

    private async Task ResolveConflictKeepServerAsync(
        Guid operationId,
        BoardItem serverItem,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Conflict auto-resolved: keeping the server version.");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.DeleteOutboxAsync(operationId, cancellationToken);

            var localRow = await FindItemAnyUserAsync(serverItem.Id, cancellationToken);
            if (localRow is not null)
            {
                var userKey = localRow.UserKey;
                var updated = BoardLocalRow.FromModel(userKey, serverItem, false);
                updated.UserKey = userKey;
                await store.UpsertItemAsync(updated, cancellationToken);

                // Newer pending operations for the same item were built against the version this
                // one conflicted with. Rebase them onto the server version so they apply on top
                // instead of conflicting one after another.
                if (serverItem.ServerUpdatedAtUtc is { } serverVersion)
                {
                    await RebasePendingOperationsAsync(userKey, serverItem.Id, serverVersion, cancellationToken);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        _cachedSnapshot = null;
        RequestSyncSoon();
    }

    private async Task RebasePendingOperationsAsync(
        string userKey,
        Guid itemId,
        DateTimeOffset serverVersion,
        CancellationToken cancellationToken)
    {
        List<BoardOutboxEntry> changed = [];
        foreach (var row in await store.ListOutboxAsync(userKey, cancellationToken))
        {
            if (!BoardOutboxReferencedIds.ReferencesItem(row.Kind, row.PayloadJson, itemId))
            {
                continue;
            }

            var remapped = BoardOutboxPayloadMapper.RemapExpectedVersion(row.Kind, row.PayloadJson, serverVersion);
            if (!string.Equals(remapped, row.PayloadJson, StringComparison.Ordinal))
            {
                row.PayloadJson = remapped;
                row.AttemptCount = 0;
                row.LastError = null;
                changed.Add(row);
            }
        }

        if (changed.Count > 0)
        {
            await store.UpdateOutboxBatchAsync(changed, cancellationToken);
        }
    }
}
