using System.Globalization;
using System.Text.Json;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Tooling;

namespace App.Web.Services;

/// <summary>Activity and timer tools: timer summary, overview, event range reads, and backfilled completions.</summary>
public sealed partial class AiAssistantService
{
    private async Task ExecuteActivityToolAsync(
        string toolName,
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        switch (toolName)
        {
            case BoardToolCatalog.Names.GetTimerSummary:
                await RunTimerSummaryAsync(userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.GetActivityOverview:
                await RunActivityOverviewAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.ListActivityEvents:
                await RunListActivityEventsAsync(root, userId, exec, cancellationToken);
                break;

            case BoardToolCatalog.Names.LogPastActivity:
                await RunLogPastActivityAsync(root, userId, exec, cancellationToken);
                break;
        }
    }

    private async Task RunTimerSummaryAsync(
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var today = await boards.TodayAsync(userId, cancellationToken);
        var summary = await stats.GetTimerSummaryAsync(userId, today, cancellationToken);
        exec.Result = JsonSerializer.Serialize(summary, Json);
        exec.IsSuccess = true;
    }

    private async Task RunActivityOverviewAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var period = root.TryGetProperty("period", out var periodProp) ? periodProp.GetString() : null;
        var tag = root.TryGetProperty("tag", out var tagProp) ? tagProp.GetString() : null;
        var overview = await stats.GetOverviewAsync(userId, period, tag, cancellationToken);
        exec.Result = FormatActivityOverview(overview);
        exec.IsSuccess = true;
    }

    private async Task RunListActivityEventsAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var startText = root.TryGetProperty("startDate", out var startProp) ? startProp.GetString() : null;
        var endText = root.TryGetProperty("endDate", out var endProp) ? endProp.GetString() : null;
        if (!TryParseIsoDate(startText, out var startDate) || !TryParseIsoDate(endText, out var endDate))
        {
            exec.Result = "Error: startDate and endDate must use yyyy-MM-dd.";
            exec.IsSuccess = false;
            return;
        }

        if (startDate > endDate)
        {
            exec.Result = "Error: startDate must be on or before endDate.";
            exec.IsSuccess = false;
            return;
        }

        if (!TryReadActivityEventType(root, out var eventType, out var eventTypeError))
        {
            exec.Result = eventTypeError;
            exec.IsSuccess = false;
            return;
        }

        var limit = root.TryGetProperty("limit", out var limitProp)
            && limitProp.ValueKind == JsonValueKind.Number
            && limitProp.TryGetInt32(out var requestedLimit)
            ? Math.Clamp(requestedLimit, 1, 200)
            : 50;
        var offset = root.TryGetProperty("offset", out var offsetProp)
            && offsetProp.ValueKind == JsonValueKind.Number
            && offsetProp.TryGetInt32(out var requestedOffset)
            ? Math.Max(0, requestedOffset)
            : 0;
        var events = await stats.GetActivityEventsAsync(
            userId,
            startDate,
            endDate,
            eventType,
            boardItemId: null,
            limit,
            offset,
            cancellationToken);
        exec.Result = FormatActivityEvents(events, startDate, endDate);
        exec.IsSuccess = true;
    }

    /// <summary>Reads the optional <c>eventType</c> filter for <c>list_activity_events</c>.</summary>
    private static bool TryReadActivityEventType(JsonElement root, out ActivityEventType? eventType, out string error)
    {
        eventType = null;
        error = string.Empty;
        if (!root.TryGetProperty("eventType", out var eventTypeProp)
            || string.IsNullOrWhiteSpace(eventTypeProp.GetString()))
        {
            return true;
        }

        if (!Enum.TryParse<ActivityEventType>(eventTypeProp.GetString(), true, out var parsedType))
        {
            error = "Error: unknown eventType.";
            return false;
        }

        eventType = parsedType;
        return true;
    }

    private async Task RunLogPastActivityAsync(
        JsonElement root,
        Guid userId,
        AiToolExecution exec,
        CancellationToken cancellationToken)
    {
        var eventTypeText = root.TryGetProperty("eventType", out var eventTypeProp) ? eventTypeProp.GetString() : null;
        if (!Enum.TryParse<ActivityEventType>(eventTypeText, true, out var eventType)
            || eventType == ActivityEventType.TimerSession)
        {
            exec.Result = "Error: eventType must be HabitPlus, HabitMinus, DailyComplete, DailyUncomplete, TodoComplete, TodoUncomplete, or DailySkip.";
            exec.IsSuccess = false;
            return;
        }

        var idText = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : null;
        if (!Guid.TryParse(idText, out var itemId))
        {
            exec.Result = "Error: valid itemId GUID is required.";
            exec.IsSuccess = false;
            return;
        }

        var today = await boards.TodayAsync(userId, cancellationToken);
        var dateText = root.TryGetProperty("date", out var dateProp) ? dateProp.GetString() : null;
        if (!TryParsePastDate(dateText, today, out var occurredOn))
        {
            exec.Result = "Error: date must be a past date as yyyy-MM-dd or 'yesterday'.";
            exec.IsSuccess = false;
            return;
        }

        var item = await boards.GetItemAsync(userId, itemId, cancellationToken);
        var section = await boards.GetItemSectionAsync(userId, itemId, cancellationToken);
        if (item is null || section is null)
        {
            exec.Result = $"Error: item {itemId} not found. Use get_snapshot to find IDs.";
            exec.IsSuccess = false;
            return;
        }

        if (!EventTypeMatchesSection(eventType, section.Value))
        {
            exec.Result = $"Error: {eventType} does not apply to a {section.Value} item.";
            exec.IsSuccess = false;
            return;
        }

        var label = root.TryGetProperty("label", out var labelProp) ? labelProp.GetString() : null;
        await boards.LogActivityOnDateAsync(
            userId,
            eventType,
            itemId,
            occurredOn,
            label,
            eventId: null,
            cancellationToken);
        exec.Result = $"Logged {eventType} for '{item.Title}' on {occurredOn:yyyy-MM-dd}.";
        exec.IsSuccess = true;
    }
}
