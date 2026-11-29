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
        return string.Equals(a.Title, b.Title, StringComparison.Ordinal) &&
               a.IsCompleted == b.IsCompleted &&
               a.Counter == b.Counter &&
               string.Equals(a.Notes ?? string.Empty, b.Notes ?? string.Empty, StringComparison.Ordinal) &&
               string.Equals(a.Tags ?? string.Empty, b.Tags ?? string.Empty, StringComparison.Ordinal) &&
               a.TrackPlus == b.TrackPlus &&
               a.TrackMinus == b.TrackMinus &&
               a.NegativeCounter == b.NegativeCounter &&
               a.ResetPeriod == b.ResetPeriod &&
               a.HabitPeriodStart == b.HabitPeriodStart &&
               a.DailyStartDate == b.DailyStartDate &&
               a.DailyRepeat == b.DailyRepeat &&
               a.DailyRepeatInterval == b.DailyRepeatInterval &&
               a.DailyWeekdays == b.DailyWeekdays &&
               a.DailyPostponedUntil == b.DailyPostponedUntil &&
               a.DailyPostponedFrom == b.DailyPostponedFrom &&
               string.Equals(a.ChecklistJson ?? string.Empty, b.ChecklistJson ?? string.Empty, StringComparison.Ordinal) &&
               a.DailyLastCompletedOn == b.DailyLastCompletedOn &&
               a.TodoDueDate == b.TodoDueDate &&
               NullableDoubleEquals(a.SortOrder, b.SortOrder) &&
               a.IsArchived == b.IsArchived;
    }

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
        var section = BoardSection.Todo;
        var localTime = DateTimeOffset.MinValue;
        var opKind = (BoardOutboxOperationKind?)null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var row = await FindItemAnyUserAsync(serverItem.Id, cancellationToken);
            if (row is not null)
            {
                // Map the local row to the current day before comparing it with the server row.
                // The raw row can keep subtask checks from an earlier cycle until a pull rewrites it.
                localItem = BoardItemMapper.WithLocalDay(row.ToModel(), row.Section, today);
                section = row.Section;
            }

            var opRow = await store.FindOutboxAsync(operationId, cancellationToken);
            if (opRow is not null)
            {
                localTime = new DateTimeOffset(opRow.CreatedAtUtc, TimeSpan.Zero);
                opKind = opRow.Kind;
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
            await ResolveConflictKeepServerAsync(operationId, serverItem, section, cancellationToken);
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

        if (localTimeInServerClock >= serverTime)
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
            await ResolveConflictKeepServerAsync(operationId, serverItem, section, cancellationToken);
        }

        return false;
    }

    private static string DescribeChangedFields(BoardItem a, BoardItem b)
    {
        List<string> fields = [];
        if (!string.Equals(a.Title, b.Title, StringComparison.Ordinal))
        {
            fields.Add("title");
        }

        if (a.IsCompleted != b.IsCompleted)
        {
            fields.Add("completed");
        }

        if (a.Counter != b.Counter || a.NegativeCounter != b.NegativeCounter)
        {
            fields.Add("counter");
        }

        if (!string.Equals(a.Notes ?? string.Empty, b.Notes ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add("notes");
        }

        if (!string.Equals(a.Tags ?? string.Empty, b.Tags ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add("tags");
        }

        if (a.TrackPlus != b.TrackPlus || a.TrackMinus != b.TrackMinus)
        {
            fields.Add("tracking");
        }

        if (a.ResetPeriod != b.ResetPeriod || a.HabitPeriodStart != b.HabitPeriodStart)
        {
            fields.Add("reset schedule");
        }

        if (a.DailyStartDate != b.DailyStartDate
            || a.DailyRepeat != b.DailyRepeat
            || a.DailyRepeatInterval != b.DailyRepeatInterval
            || a.DailyWeekdays != b.DailyWeekdays
            || a.DailyPostponedUntil != b.DailyPostponedUntil
            || a.DailyPostponedFrom != b.DailyPostponedFrom
            || a.DailyLastCompletedOn != b.DailyLastCompletedOn)
        {
            fields.Add("daily schedule");
        }

        if (!string.Equals(a.ChecklistJson ?? string.Empty, b.ChecklistJson ?? string.Empty, StringComparison.Ordinal))
        {
            fields.Add("checklist");
        }

        if (a.TodoDueDate != b.TodoDueDate)
        {
            fields.Add("due date");
        }

        if (!NullableDoubleEquals(a.SortOrder, b.SortOrder))
        {
            fields.Add("order");
        }

        if (a.IsArchived != b.IsArchived)
        {
            fields.Add("archived");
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
        BoardSection section,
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
                var updated = BoardLocalRow.FromModel(section, userKey, serverItem, false);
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
