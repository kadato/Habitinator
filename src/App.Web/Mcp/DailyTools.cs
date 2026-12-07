using System.ComponentModel;
using System.Globalization;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class DailyTools(BoardPersistenceService boards, IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.DailyCompleteForDate, Title = "Complete daily for date", OpenWorld = true, Destructive = false)]
    [Description("Marks a daily complete for a past calendar date in yyyy-MM-dd form or 'yesterday'. Resolves by itemId or title. For today, use toggle_item instead. Returns the updated daily. Throws when not found.")]
    public async Task<BoardItem> CompleteForDate(
        [Description("Date as yyyy-MM-dd or 'yesterday'.")] string date,
        [Description("Daily item id. Optional if title is provided.")] Guid? itemId = null,
        [Description("Daily title to match if itemId is omitted.")] string? title = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var today = await boards.TodayAsync(userId, cancellationToken);
        var day = McpInput.ParseDate(date, today: today);
        var resolvedId = await McpItemResolver.ResolveItemIdAsync(boards, userId, itemId, title, BoardSection.Daily, cancellationToken: cancellationToken);
        _ = await boards.GetItemAsync(userId, resolvedId, cancellationToken)
            ?? throw new McpFieldException("itemId",
                $"no daily found with id {resolvedId:D}. Check it with get_snapshot or search_items.");

        var result = await boards.CompleteDailyForDateAsync(userId, resolvedId, day, null, cancellationToken);
        return result.Item
            ?? throw new McpFieldException("date",
                $"expected a date before today ({today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}), got {McpInput.PreviewReceived(date)}. Past daily completion is append-only.");
    }

    [McpServerTool(Name = BoardToolCatalog.Names.DailySkipForDate, Title = "Skip daily for date", OpenWorld = true, Destructive = false)]
    [Description("Marks a scheduled day, including today, as skipped using yyyy-MM-dd or 'yesterday'. Resolves by itemId or title. The skipped day bridges the streak and is not due. Returns the updated daily.")]
    public async Task<BoardItem> SkipForDate(
        [Description("Date as yyyy-MM-dd or 'yesterday'.")] string date,
        [Description("Daily item id. Optional if title is provided.")] Guid? itemId = null,
        [Description("Daily title to match if itemId is omitted.")] string? title = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var today = await boards.TodayAsync(userId, cancellationToken);
        var day = McpInput.ParseDate(date, today: today);
        var resolvedId = await McpItemResolver.ResolveItemIdAsync(boards, userId, itemId, title, BoardSection.Daily, cancellationToken: cancellationToken);
        _ = await boards.GetItemAsync(userId, resolvedId, cancellationToken)
            ?? throw new McpFieldException("itemId",
                $"no daily found with id {resolvedId:D}. Check it with get_snapshot or search_items.");

        var result = await boards.SkipDailyForDateAsync(userId, resolvedId, day, null, cancellationToken);
        return result.Item
            ?? throw new McpFieldException("date",
                $"expected a date before today ({today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}), got {McpInput.PreviewReceived(date)}. Past daily completion is append-only.");
    }

    [McpServerTool(Name = BoardToolCatalog.Names.UpdateDaily, Title = "Update daily", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Updates daily fields: title, notes, tags, start date, repeat schedule, streak counter, weekdays mask, checklist, sort order. Omit a field to keep its value. Pass an empty string to clear notes, tags, start date, or the checklist.")]
    public async Task<BoardItem> UpdateDaily( // NOSONAR: MCP tool parameters form the public tool schema.
        [Description("Daily item id.")] Guid itemId,
        [Description("Title, 1 to 200 chars, or null to keep.")] string? title = null,
        [Description("Notes up to 4000 chars, or null to keep. Empty string clears.")] string? notes = null,
        [Description("Tags as comma-separated string or array of strings up to 500 chars, or null to keep. Empty string clears.")] string? tags = null,
        [Description("Start date as yyyy-MM-dd, or null to keep. Empty string clears.")] string? startDate = null,
        [Description("Repeat: Daily, Weekly, Monthly, or Yearly, or null to keep.")] DailyRepeatType? repeat = null,
        [Description("Repeat interval, 1 to 999, or null to keep.")] int? repeatInterval = null,
        [Description("Manual streak counter, 0 to 9999, or null to keep.")] int? counter = null,
        [Description("Weekday bitmask for weekly repeats, 0 means no mask, or null to keep.")] int? weekdays = null,
        [Description("Weekday names like [\"Mon\", \"Wed\", \"Fri\"], or null to keep. Alternative to bitmask.")] IReadOnlyList<string>? weekdayNames = null,
        [Description("Checklist as JSON string or native array of {text, isDone}, or null to keep. Empty string clears.")] string? checklistJson = null,
        [Description("Sort order position value, or null to keep. Prefer reorder_item to move items.")] double? sortOrder = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await boards.GetItemAsync(userId, itemId, cancellationToken) as DailyItem
            ?? throw new McpFieldException("itemId",
                $"no daily found with id {itemId:D}. Check it with get_snapshot or search_items.");

        McpInput.CheckNotes(notes);
        var canonicalTags = tags is null ? null : McpInput.CanonicalTags(tags);
        McpInput.CheckTags(canonicalTags);
        var args = UpdateDailyArgs.From(current) with
        {
            Title = title is null ? current.Title : McpInput.CleanTitle(title),
            Notes = notes ?? current.Notes,
            Tags = canonicalTags ?? current.Tags,
            StartDate = startDate is null ? current.DailyStartDate : McpInput.ParseNullableDate(startDate, nameof(startDate)),
            Repeat = repeat ?? current.DailyRepeat,
            RepeatInterval = McpInput.ResolveRepeatInterval(repeatInterval, current.DailyRepeatInterval),
            ChecklistJson = checklistJson is null ? current.ChecklistJson : McpInput.NormalizedChecklist(EmptyToNull(checklistJson)),
            Counter = McpInput.ResolveDailyCounter(counter, current.Counter),
            SortOrder = sortOrder ?? current.SortOrder,
            Weekdays = McpInput.ResolveWeekdaysWithNames(weekdays, weekdayNames, current.DailyWeekdays),
        };
        var result = await boards.UpdateDailyAsync(userId, itemId, args, cancellationToken);
        return result.Status switch
        {
            BoardMutationStatus.Ok when result.Item is not null => result.Item,
            BoardMutationStatus.NotFound => throw new McpFieldException("itemId",
                $"no daily found with id {itemId:D}. Check it with get_snapshot or search_items."),
            _ => throw new McpProtocolException("Version conflict. Read the item again and retry.", McpErrorCode.InvalidRequest),
        };
    }

    private static string? EmptyToNull(string? value) => value is not null && value.Length == 0 ? null : value;
}
