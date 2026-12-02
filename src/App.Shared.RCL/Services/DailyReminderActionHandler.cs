using System.Text.Json;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>What happened when a daily reminder action was applied.</summary>
public enum DailyReminderActionOutcome
{
    /// <summary>The action id is not a daily reminder action.</summary>
    Ignored,

    /// <summary>The returning data was missing or malformed.</summary>
    Invalid,

    /// <summary>The daily was already completed, skipped, or no longer exists.</summary>
    NoLongerApplies,

    /// <summary>The daily was completed or skipped.</summary>
    Applied
}

/// <summary>
///     Applies the Done and Skip actions from a daily reminder. Shared by the MAUI notification
///     handler so the payload contract and board calls are testable without a device.
/// </summary>
public static class DailyReminderActionHandler
{
    public static async Task<DailyReminderActionOutcome> ApplyAsync(
        int actionId,
        string? returningData,
        DateOnly today,
        IBoardMutationService board,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(board);

        if (!DailyReminderActionIds.IsReminderAction(actionId))
        {
            return DailyReminderActionOutcome.Ignored;
        }

        if (string.IsNullOrWhiteSpace(returningData))
        {
            return DailyReminderActionOutcome.Invalid;
        }

        DailyReminderActionPayload? payload;
        try
        {
            payload = SharedJson.Deserialize<DailyReminderActionPayload>(returningData);
        }
        catch (JsonException)
        {
            return DailyReminderActionOutcome.Invalid;
        }
        catch (NotSupportedException)
        {
            return DailyReminderActionOutcome.Invalid;
        }

        if (payload is null)
        {
            return DailyReminderActionOutcome.Invalid;
        }

        var result = actionId == DailyReminderActionIds.Complete
            ? await CompleteAsync(board, payload, today, cancellationToken)
            : await board.SkipDailyForDateAsync(payload.ItemId, payload.Date, cancellationToken);

        return result is null
            ? DailyReminderActionOutcome.NoLongerApplies
            : DailyReminderActionOutcome.Applied;
    }

    /// <summary>
    ///     Today's reminder completes through the open-occurrence path, which also clears a
    ///     postponement or skip. The backdating path only accepts past days, so a notification from a
    ///     previous day still uses that path.
    /// </summary>
    private static Task<DailyItem?> CompleteAsync(
        IBoardMutationService board,
        DailyReminderActionPayload payload,
        DateOnly today,
        CancellationToken cancellationToken) =>
        payload.Date == today
            ? board.CompleteDailyAsync(payload.ItemId, cancellationToken)
            : board.CompleteDailyForDateAsync(payload.ItemId, payload.Date, cancellationToken);
}
