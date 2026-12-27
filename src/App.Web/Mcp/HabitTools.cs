using System.ComponentModel;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;
using App.Web.Services;
using App.Web.Tooling;

using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace App.Web.Mcp;

[McpServerToolType]
public sealed class HabitTools(BoardPersistenceService boards, IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.HabitPlus, Title = "Add habit plus tick", OpenWorld = true, Destructive = false)]
    [Description(BoardToolCatalog.Descriptions.HabitPlus + " Resolves by itemId or title. Returns the updated habit.")]
    public async Task<BoardItem> HabitPlus(
        [Description("Habit item id. Optional if title is provided.")] Guid? itemId = null,
        [Description("Habit title to match if itemId is omitted.")] string? title = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var resolvedId = await McpItemResolver.ResolveItemIdAsync(boards, userId, itemId, title, BoardSection.Habit, cancellationToken: cancellationToken);
        var result = await boards.IncrementHabitPlusAsync(userId, resolvedId, null, cancellationToken);
        if (result.Item is { } item)
        {
            return item;
        }

        if (result.Status == BoardMutationStatus.NotFound
            && await boards.GetItemAsync(userId, resolvedId, cancellationToken) is HabitItem { TrackPlus: false })
        {
            throw new McpFieldException("itemId",
                $"habit {resolvedId:D} has plus tracking disabled. Enable trackPlus with update_habit.");
        }

        throw new McpFieldException("itemId",
            $"no habit found with id {resolvedId:D}. Check it with get_snapshot or search_items.");
    }

    [McpServerTool(Name = BoardToolCatalog.Names.HabitMinus, Title = "Add habit minus tick", OpenWorld = true, Destructive = false)]
    [Description(BoardToolCatalog.Descriptions.HabitMinus + " Resolves by itemId or title. Returns the updated habit.")]
    public async Task<BoardItem> HabitMinus(
        [Description("Habit item id. Optional if title is provided.")] Guid? itemId = null,
        [Description("Habit title to match if itemId is omitted.")] string? title = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var resolvedId = await McpItemResolver.ResolveItemIdAsync(boards, userId, itemId, title, BoardSection.Habit, cancellationToken: cancellationToken);
        var result = await boards.IncrementHabitMinusAsync(userId, resolvedId, null, cancellationToken);
        if (result.Item is { } item)
        {
            return item;
        }

        if (result.Status == BoardMutationStatus.NotFound
            && await boards.GetItemAsync(userId, resolvedId, cancellationToken) is HabitItem { TrackMinus: false })
        {
            throw new McpFieldException("itemId",
                $"habit {resolvedId:D} has minus tracking disabled. Enable trackMinus with update_habit.");
        }

        throw new McpFieldException("itemId",
            $"no habit found with id {resolvedId:D}. Check it with get_snapshot or search_items.");
    }

    [McpServerTool(Name = BoardToolCatalog.Names.UpdateHabit, Title = "Update habit", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Updates habit fields: title, notes, tags, tracking flags, reset period, due weekdays, counters, goal, checklist, sort order. Omit a field to keep its value. Pass an empty string to clear notes, tags, or the checklist. Pass 0 as targetCount to clear the goal.")]
    public async Task<BoardItem> UpdateHabit( // NOSONAR: MCP tool parameters form the public tool schema.
        [Description("Habit item id.")] Guid itemId,
        [Description("Title, 1 to 200 chars.")] string? title = null,
        [Description("Notes up to 4000 chars, or null to keep. Empty string clears.")] string? notes = null,
        [Description("Tags as comma-separated string or array of strings up to 500 chars, or null to keep. Empty string clears.")] string? tags = null,
        [Description("Track plus ticks, or null to keep.")] bool? trackPlus = null,
        [Description("Track minus ticks, or null to keep.")] bool? trackMinus = null,
        [Description("Reset period: Daily, Weekly, or Monthly.")] HabitResetPeriod? resetPeriod = null,
        [Description("Plus counter, zero or more, or null to keep.")] int? counter = null,
        [Description("Minus counter, zero or more, or null to keep.")] int? negativeCounter = null,
        [Description("Habit goal for the current reset period, or null to keep. Pass 0 to clear the goal.")] int? targetCount = null,
        [Description("Due weekday bitmask, or null to keep. 0 means every day. Bit 1 << (int)DayOfWeek.")] int? weekdays = null,
        [Description("Due weekday names like [\"Mon\", \"Wed\", \"Fri\"], or null. 'all' means every day.")] IReadOnlyList<string>? weekdayNames = null,
        [Description("Checklist as JSON string or native array of {text, isDone}, or null to keep. Empty string clears.")] string? checklistJson = null,
        [Description("Sort order position value, or null to keep. Prefer reorder_item to move items.")] double? sortOrder = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await boards.GetItemAsync(userId, itemId, cancellationToken) as HabitItem
            ?? throw new McpFieldException("itemId",
                $"no habit found with id {itemId:D}. Check it with get_snapshot or search_items.");

        McpInput.CheckNotes(notes);
        var canonicalTags = tags is null ? null : McpInput.CanonicalTags(tags);
        McpInput.CheckTags(canonicalTags);
        var args = UpdateHabitArgs.From(current) with
        {
            Title = title is null ? current.Title : McpInput.CleanTitle(title),
            Notes = notes ?? current.Notes,
            Tags = canonicalTags ?? current.Tags,
            TrackPlus = trackPlus ?? current.TrackPlus,
            TrackMinus = trackMinus ?? current.TrackMinus,
            ResetPeriod = resetPeriod ?? current.ResetPeriod,
            Counter = McpInput.ResolveHabitCounter(counter, current.Counter, "Counter"),
            NegativeCounter = McpInput.ResolveHabitCounter(negativeCounter, current.NegativeCounter, "Negative counter"),
            TargetCount = targetCount is null ? current.TargetCount : HabitGoal.Normalize(targetCount),
            Weekdays = weekdays is null && weekdayNames is null
                ? current.HabitWeekdays
                : HabitSchedule.Normalize(McpInput.ResolveWeekdaysWithNames(weekdays, weekdayNames, current.HabitWeekdays)),
            ChecklistJson = checklistJson is null ? current.ChecklistJson : McpInput.NormalizedChecklist(EmptyToNull(checklistJson)),
            SortOrder = sortOrder ?? current.SortOrder,
        };
        var result = await boards.UpdateHabitAsync(userId, itemId, args, cancellationToken);
        return result.Status switch
        {
            BoardMutationStatus.Ok when result.Item is not null => result.Item,
            BoardMutationStatus.NotFound => throw new McpFieldException("itemId",
                $"no habit found with id {itemId:D}. Check it with get_snapshot or search_items."),
            _ => throw new McpProtocolException("Version conflict. Read the item again and retry.", McpErrorCode.InvalidRequest),
        };
    }

    private static string? EmptyToNull(string? value) => value is not null && value.Length == 0 ? null : value;
}
