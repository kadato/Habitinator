using System.ComponentModel;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class ActivityTools(
    ActivityStatisticsService stats,
    BoardPersistenceService boards,
    IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.GetOverview, Title = "Get activity overview", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads activity overview: dashboard plus daily and habit contributions for a period and optional tag.")]
    public async Task<ActivityOverviewDto> GetOverview(
        [Description("Period key such as last_7_days, last_30_days, or null for default.")] string? period = null,
        [Description("Tag filter, or null for all.")] string? tag = null,
        CancellationToken cancellationToken = default)
        => await stats.GetOverviewAsync(McpUser.RequireId(http), period, tag, cancellationToken);

    [McpServerTool(Name = BoardToolCatalog.Names.GetDashboard, Title = "Get activity dashboard", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads the activity dashboard heatmap data for a period and optional tag.")]
    public async Task<ActivityDashboardDto> GetDashboard(
        [Description("Period key or null for default.")] string? period = null,
        [Description("Tag filter, or null for all.")] string? tag = null,
        CancellationToken cancellationToken = default)
        => await stats.GetDashboardAsync(McpUser.RequireId(http), period, tag, cancellationToken);

    [McpServerTool(Name = BoardToolCatalog.Names.GetDailyContributions, Title = "Get daily contributions", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads daily contribution rows for a period and optional tag.")]
    public async Task<DailyContributionsViewDto> GetDailyContributions(
        [Description("Period key or null for default.")] string? period = null,
        [Description("Tag filter, or null for all.")] string? tag = null,
        CancellationToken cancellationToken = default)
        => await stats.GetDailyContributionsAsync(McpUser.RequireId(http), period, tag, cancellationToken);

    [McpServerTool(Name = BoardToolCatalog.Names.GetHabitContributions, Title = "Get habit contributions", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads habit contribution rows for a period and optional tag.")]
    public async Task<HabitContributionsViewDto> GetHabitContributions(
        [Description("Period key or null for default.")] string? period = null,
        [Description("Tag filter, or null for all.")] string? tag = null,
        CancellationToken cancellationToken = default)
        => await stats.GetHabitContributionsAsync(McpUser.RequireId(http), period, tag, cancellationToken);

    [McpServerTool(Name = BoardToolCatalog.Names.GetDayDetail, Title = "Get activity day detail", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Reads activity detail for one calendar date in yyyy-MM-dd form with an optional tag filter.")]
    public async Task<ActivityDayDetailDto> GetDayDetail(
        [Description("Date as yyyy-MM-dd.")] string date,
        [Description("Tag filter, or null for all.")] string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var today = await boards.TodayAsync(userId, cancellationToken);
        var day = McpInput.ParseDate(date, today: today);

        return await stats.GetActivityDayDetailAsync(userId, day, tag, cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.ListActivityEvents, Title = "List activity events", ReadOnly = true, OpenWorld = false, Destructive = false)]
    [Description("Queries activity events across a date range with optional filtering by event type and board item. Pass offset to read the next page.")]
    public async Task<IReadOnlyList<ActivityDayEventDto>> ListActivityEvents(
        [Description("Start date as yyyy-MM-dd.")] string startDate,
        [Description("End date as yyyy-MM-dd.")] string endDate,
        [Description("Event type filter, or null for all.")] ActivityEventType? eventType = null,
        [Description("Board item ID filter, or null for all.")] Guid? boardItemId = null,
        [Description("Maximum events to return, from 1 to 200. Default is 50.")] int? limit = 50,
        [Description("Events to skip before the page, newest first. Default is 0.")] int? offset = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var today = await boards.TodayAsync(userId, cancellationToken);
        var start = McpInput.ParseDate(startDate, today: today);
        var end = McpInput.ParseDate(endDate, today: today);
        if (start > end)
        {
            throw new McpFieldException(nameof(startDate),
                $"expected a date on or before endDate {McpInput.PreviewReceived(endDate)}, got {McpInput.PreviewReceived(startDate)}.");
        }

        return await stats.GetActivityEventsAsync(
            userId,
            start,
            end,
            eventType,
            boardItemId,
            limit ?? 50,
            Math.Max(0, offset ?? 0),
            cancellationToken);
    }

    [McpServerTool(Name = BoardToolCatalog.Names.LogActivity, Title = "Log activity event", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Logs one activity event such as a habit tick or daily completion. Set date to backfill a past local day. Reuse eventId on retry so the server logs the event once. For focus timer sessions, use log_timer_session instead.")]
    public async Task<string> LogActivity(
        [Description("Event type: HabitPlus, HabitMinus, DailyComplete, DailyUncomplete, TodoComplete, TodoUncomplete, DailySkip.")] ActivityEventType eventType,
        [Description("Related board item id, or null.")] Guid? boardItemId = null,
        [Description("Free text label such as Deep work, or null. Max 500 chars.")] string? customLabel = null,
        [Description("Optional backfill date as yyyy-MM-dd or 'yesterday'. Null logs now.")] string? date = null,
        [Description("Idempotency key. Reuse it on retry. Null generates one.")] Guid? eventId = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        if (eventType == ActivityEventType.TimerSession)
        {
            throw new McpFieldException(nameof(eventType),
                "expected HabitPlus, HabitMinus, DailyComplete, DailyUncomplete, TodoComplete, TodoUncomplete, or DailySkip. Use log_timer_session for TimerSession events.");
        }

        McpInput.CheckCustomLabel(customLabel);
        if (boardItemId.HasValue && await boards.GetItemAsync(userId, boardItemId.Value, cancellationToken) is null)
        {
            throw new McpFieldException(nameof(boardItemId),
                $"no item found with id {boardItemId.Value:D}. Check it with get_snapshot or search_items.");
        }

        var today = await boards.TodayAsync(userId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(date))
        {
            var occurredOn = McpInput.ParseDate(date, today: today);
            if (occurredOn > today)
            {
                throw new McpFieldException(nameof(date),
                    $"expected today or a past date, got {McpInput.PreviewReceived(date)}.");
            }

            if (occurredOn < today)
            {
                await boards.LogActivityOnDateAsync(
                    userId,
                    eventType,
                    boardItemId,
                    occurredOn,
                    customLabel,
                    eventId,
                    cancellationToken);
                return $"Logged for {occurredOn:yyyy-MM-dd}.";
            }
        }

        await boards.LogActivityAsync(userId, eventType, boardItemId, null, customLabel, eventId, cancellationToken);
        return "Logged.";
    }
}
