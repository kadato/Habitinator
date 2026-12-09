using System.Net;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services.Remote;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace App.Shared.RCL.Services.Board.Local;

public sealed partial class LocalFirstBoardDataService
{
    private async Task<bool> DrainOneForBatchAsync(Guid operationId, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteOutboxRemoteByIdAsync(operationId, remote, cancellationToken);
            await DropOutboxOperationAsync(operationId, cancellationToken);
            return true;
        }
        catch (BoardRemoteConflictException ex)
        {
            return await HandleRemoteConflictAsync(operationId, ex, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Outbox operation {OperationId} failed.", operationId);
            await RecordOutboxFailureAsync(operationId, ex.Message, IsTransientFailure(ex), cancellationToken);
            return false;
        }
    }

    private async Task ExecuteOutboxRemoteByIdAsync(Guid operationId, RemoteBoardDataService api,
        CancellationToken cancellationToken)
    {
        BoardOutboxEntry head;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            head = await store.FindOutboxAsync(operationId, cancellationToken)
                   ?? throw new InvalidOperationException("Outbox entry disappeared.");
            _inFlightOutboxOperations.Add(operationId);
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            await ExecuteOutboxRemoteAsync(head, api, cancellationToken);
        }
        finally
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                _inFlightOutboxOperations.Remove(operationId);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private static T DeserializePayload<T>(BoardOutboxEntry head, string failureMessage)
    {
        return SharedJson.Deserialize<T>(head.PayloadJson)
               ?? throw new InvalidOperationException(failureMessage);
    }

    private async Task ExecuteOutboxRemoteAsync(BoardOutboxEntry head, RemoteBoardDataService api, CancellationToken cancellationToken)
    {
        async Task Patch(Guid itemId, BoardItem? updated) =>
            await PatchLocalAsync(itemId, head.UserKey, updated, cancellationToken);

        switch (head.Kind)
        {
            case BoardOutboxOperationKind.Create:
                {
                    var p = DeserializePayload<CreateOutboxPayload>(head, "Invalid create payload.");
                    var serverItem = await api.CreateItemAsync(p.Section, p.Title, p.ClientItemId, head.OperationId, cancellationToken);
                    await CommitCreateSuccessAsync(head.OperationId, p.ClientItemId, serverItem, head.UserKey, cancellationToken);
                    return;
                }
            case BoardOutboxOperationKind.Rename:
                {
                    var p = DeserializePayload<RenameOutboxPayload>(head, "Invalid rename payload.");
                    var updated = await api.RenameItemAsync(
                        p.Section,
                        p.ItemId,
                        p.Title,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.Delete:
                {
                    var p = DeserializePayload<SectionItemOutboxPayload>(head, "Invalid delete payload.");
                    _ = await api.DeleteItemAsync(
                        p.Section,
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    return;
                }
            case BoardOutboxOperationKind.Toggle:
                {
                    var p = DeserializePayload<SectionItemOutboxPayload>(head, "Invalid toggle payload.");
                    var updated = await api.ToggleItemAsync(
                        p.Section,
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    updated ??= await api.GetItemAsync(p.ItemId, cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.CompleteDailyForDate:
                {
                    var p = DeserializePayload<CompleteDailyOutboxPayload>(head, "Invalid complete-daily payload.");
                    var updated = await api.CompleteDailyForDateAsync(
                        p.ItemId,
                        p.CompletedOn,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    updated ??= await api.GetItemAsync(p.ItemId, cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.SkipDailyForDate:
                {
                    var p = DeserializePayload<SkipDailyOutboxPayload>(head, "Invalid skip-daily payload.");
                    var updated = await api.SkipDailyForDateAsync(
                        p.ItemId,
                        p.SkippedOn,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    updated ??= await api.GetItemAsync(p.ItemId, cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.PostponeDaily:
                {
                    var p = DeserializePayload<PostponeDailyOutboxPayload>(head, "Invalid postpone-daily payload.");
                    var updated = await api.PostponeDailyAsync(
                        p.ItemId,
                        p.Until,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    updated ??= await api.GetItemAsync(p.ItemId, cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.HabitIncrement:
                {
                    var p = DeserializePayload<ItemIdOutboxPayload>(head, "Invalid habit+ payload.");
                    var updated = await api.IncrementHabitPlusAsync(
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.HabitDecrement:
                {
                    var p = DeserializePayload<ItemIdOutboxPayload>(head, "Invalid habit- payload.");
                    var updated = await api.IncrementHabitMinusAsync(
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.UpdateHabit:
                {
                    var p = DeserializePayload<UpdateHabitOutboxPayload>(head, "Invalid habit update payload.");
                    var updated = await api.UpdateHabitAsync(
                        p.ItemId,
                        new UpdateHabitArgs(
                            p.Title,
                            p.Notes,
                            p.Tags,
                            p.TrackPlus,
                            p.TrackMinus,
                            p.ResetPeriod,
                            p.Counter,
                            p.NegativeCounter,
                            p.ChecklistJson,
                            p.SortOrder,
                            TargetCount: p.TargetCount,
                            Weekdays: p.Weekdays,
                            Priority: p.Priority),
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.UpdateTodo:
                {
                    var p = DeserializePayload<UpdateTodoOutboxPayload>(head, "Invalid todo update payload.");
                    var updated = await api.UpdateTodoAsync(
                        p.ItemId,
                        new UpdateTodoArgs(
                            p.Title,
                            p.Notes,
                            p.Tags,
                            p.ChecklistJson,
                            p.DueDate,
                            p.SortOrder,
                            null,
                            p.Repeat,
                            p.RepeatInterval,
                            p.RepeatEndDate,
                            p.RepeatAnchorDay,
                            p.Priority),
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.UpdateDaily:
                {
                    var p = DeserializePayload<UpdateDailyOutboxPayload>(head, "Invalid daily update payload.");
                    var updated = await api.UpdateDailyAsync(
                        p.ItemId,
                        new UpdateDailyArgs(
                            p.Title,
                            p.Notes,
                            p.Tags,
                            p.StartDate,
                            p.Repeat,
                            p.RepeatInterval,
                            p.ChecklistJson,
                            p.Counter,
                            p.SortOrder,
                            null,
                            p.Weekdays,
                            p.Priority,
                            p.RestoreOccurrenceState,
                            p.PostponedUntil,
                            p.PostponedFrom,
                            p.SkippedOn),
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.Archive:
                {
                    var p = DeserializePayload<SectionItemOutboxPayload>(head, "Invalid archive payload.");
                    var updated = await api.ArchiveItemAsync(
                        p.Section,
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.Unarchive:
                {
                    var p = DeserializePayload<SectionItemOutboxPayload>(head, "Invalid unarchive payload.");
                    var updated = await api.UnarchiveItemAsync(
                        p.Section,
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            case BoardOutboxOperationKind.Move:
                {
                    var p = DeserializePayload<MoveOutboxPayload>(head, "Invalid move payload.");
                    var updated = await api.MoveItemAsync(
                        p.Section,
                        p.TargetSection,
                        p.ItemId,
                        head.OperationId,
                        p.ExpectedServerUpdatedAtUtc,
                        cancellationToken);
                    await Patch(p.ItemId, updated);
                    return;
                }
            default:
                throw new InvalidOperationException($"Unknown outbox kind {head.Kind}.");
        }
    }

    private async Task DropOutboxOperationAsync(Guid operationId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await store.DeleteOutboxAsync(operationId, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RecordOutboxFailureAsync(Guid operationId, string message, bool transient, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var still = await store.FindOutboxAsync(operationId, cancellationToken);
            if (still is not null)
            {
                still.AttemptCount++;
                still.LastAttemptUtc = DateTime.UtcNow;
                still.LastError = message;
                still.LastFailureWasTransient = transient;
                await store.UpdateOutboxAsync(still, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    ///     Problems that say nothing about the operation itself. They still back off, but
    ///     they must not count toward the quarantine limit, or a short server outage would
    ///     hold a user's edits behind a manual retry.
    /// </summary>
    private static bool IsTransientFailure(Exception ex) =>
        ex switch
        {
            TaskCanceledException => true,
            HttpRequestException { StatusCode: null } => true,
            HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout } => true,
            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => true,
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => true,
            HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => true,
            HttpRequestException request => (int?)request.StatusCode >= 500,
            _ => false
        };

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, Math.Min(attempt, 8))));
}
