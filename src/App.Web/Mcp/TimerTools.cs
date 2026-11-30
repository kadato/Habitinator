using System.ComponentModel;

using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class TimerTools(
    BoardPersistenceService boards,
    ActivityStatisticsService stats,
    IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.GetTimerSummary, Title = "Get focus timer summary", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Returns a summary of focus timer sessions for a date: total focus minutes, session count, and breakdown. Defaults to today.")]
    public async Task<TimerSummaryDto> GetTimerSummary(
        [Description("Date as yyyy-MM-dd. Defaults to today.")] string? date = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var today = await boards.TodayAsync(userId, cancellationToken);
        DateOnly day = date is not null ? McpInput.ParseDate(date, today: today) : today;
        return await stats.GetTimerSummaryAsync(userId, day, cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.LogTimerSession, Title = "Log focus timer session", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Logs a focus timer session of 1 second to 24 hours. Reuse eventId on retry so the server logs the session once. To link the session to a board item, pass boardItemId.")]
    public async Task<string> LogTimerSession(
        [Description("Duration in seconds, 1 to 86400.")] int durationSeconds,
        [Description("Related board item id, or null.")] Guid? boardItemId = null,
        [Description("Free text label such as Deep work, or null. Max 500 chars.")] string? customLabel = null,
        [Description("Idempotency key. Reuse it on retry. Null generates one.")] Guid? eventId = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        if (durationSeconds is < 1 or > 86400)
        {
            throw new McpFieldException(nameof(durationSeconds),
                $"expected 1 to 86400, got {durationSeconds}.");
        }

        McpInput.CheckCustomLabel(customLabel);
        if (boardItemId.HasValue && await boards.GetItemAsync(userId, boardItemId.Value, cancellationToken) is null)
        {
            throw new McpFieldException(nameof(boardItemId),
                $"no item found with id {boardItemId.Value:D}. Check it with get_snapshot or search_items.");
        }

        await boards.LogTimerSessionAsync(
            userId,
            TimeSpan.FromSeconds(durationSeconds),
            boardItemId,
            customLabel,
            eventId,
            cancellationToken);
        return $"Logged {durationSeconds}s timer session.";
    }
}
