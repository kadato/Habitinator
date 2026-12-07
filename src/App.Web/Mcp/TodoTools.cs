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
public sealed class TodoTools(BoardPersistenceService boards, IHttpContextAccessor http)
{
    [McpServerTool(Name = BoardToolCatalog.Names.UpdateTodo, Title = "Update todo", Idempotent = true, OpenWorld = true, Destructive = false)]
    [Description("Updates todo fields: title, notes, tags, due date, repeat rule, checklist, sort order. Omit a field to keep its value. Pass an empty string to clear notes, tags, due date, repeat end date, or the checklist.")]
    public async Task<BoardItem> UpdateTodo( // NOSONAR: MCP tool parameters form the public tool schema.
        [Description("Todo item id.")] Guid itemId,
        [Description("Title, 1 to 200 chars, or null to keep.")] string? title = null,
        [Description("Notes up to 4000 chars, or null to keep. Empty string clears.")] string? notes = null,
        [Description("Tags as comma-separated string or array of strings up to 500 chars, or null to keep. Empty string clears.")] string? tags = null,
        [Description("Due date as yyyy-MM-dd, or null to keep. Empty string clears the due date and the repeat rule.")] string? dueDate = null,
        [Description("Repeat rule: None, Daily, Weekly, Monthly, or Yearly, or null to keep. A repeat needs a due date.")] TodoRepeatType? repeat = null,
        [Description("Repeat interval from 1 to 999, or null to keep.")] int? repeatInterval = null,
        [Description("Last date the repeat may occur as yyyy-MM-dd, or null to keep. Empty string clears the end date.")] string? repeatEndDate = null,
        [Description("Checklist as JSON string or native array of {text, isDone}, or null to keep. Empty string clears.")] string? checklistJson = null,
        [Description("Sort order position value, or null to keep. Prefer reorder_item to move items.")] double? sortOrder = null,
        CancellationToken cancellationToken = default)
    {
        var userId = McpUser.RequireId(http);
        var current = await boards.GetItemAsync(userId, itemId, cancellationToken) as TodoItem
            ?? throw new McpFieldException("itemId",
                $"no todo found with id {itemId:D}. Check it with get_snapshot or search_items.");

        McpInput.CheckNotes(notes);
        var canonicalTags = tags is null ? null : McpInput.CanonicalTags(tags);
        McpInput.CheckTags(canonicalTags);
        CheckRepeatInterval(repeatInterval);
        var due = ResolveDueDate(current, dueDate);
        var repeatRule = ResolveRepeat(current, repeat, due);
        var end = ResolveRepeatEnd(current, repeatEndDate, due);

        var args = UpdateTodoArgs.From(current) with
        {
            Title = title is null ? current.Title : McpInput.CleanTitle(title),
            Notes = notes ?? current.Notes,
            Tags = canonicalTags ?? current.Tags,
            ChecklistJson = checklistJson is null ? current.ChecklistJson : McpInput.NormalizedChecklist(EmptyToNull(checklistJson)),
            DueDate = due,
            Repeat = repeatRule,
            RepeatInterval = repeatInterval ?? current.TodoRepeatInterval,
            RepeatEndDate = end,
            RepeatAnchorDay = dueDate is not null || repeat is not null
                ? TodoRepeatSchedule.AnchorDayFor(repeatRule, due)
                : current.TodoRepeatAnchorDay,
            SortOrder = sortOrder ?? current.SortOrder,
        };
        var result = await boards.UpdateTodoAsync(userId, itemId, args, cancellationToken);
        return result.Status switch
        {
            BoardMutationStatus.Ok when result.Item is not null => result.Item,
            BoardMutationStatus.NotFound => throw new McpFieldException("itemId",
                $"no todo found with id {itemId:D}. Check it with get_snapshot or search_items."),
            _ => throw new McpProtocolException("Version conflict. Read the item again and retry.", McpErrorCode.InvalidRequest),
        };
    }

    private static void CheckRepeatInterval(int? repeatInterval)
    {
        if (repeatInterval is { } interval && interval is < 1 or > TodoRepeatSchedule.MaxInterval)
        {
            throw new McpFieldException("repeatInterval",
                $"expected 1 to {TodoRepeatSchedule.MaxInterval}, got {interval.ToString(CultureInfo.InvariantCulture)}.");
        }
    }

    private static DateOnly? ResolveDueDate(TodoItem current, string? dueDate) =>
        dueDate is null ? current.TodoDueDate : McpInput.ParseNullableDate(dueDate, nameof(dueDate));

    private static TodoRepeatType ResolveRepeat(TodoItem current, TodoRepeatType? repeat, DateOnly? due)
    {
        var rule = repeat is null ? current.TodoRepeat : TodoRepeatSchedule.Normalize(repeat.Value);
        if (repeat is not null && rule != TodoRepeatType.None && due is null)
        {
            throw new McpFieldException("dueDate", "a repeat needs a due date. Set dueDate first.");
        }

        return rule;
    }

    private static DateOnly? ResolveRepeatEnd(TodoItem current, string? repeatEndDate, DateOnly? due)
    {
        var end = repeatEndDate is null
            ? current.TodoRepeatEndDate
            : McpInput.ParseNullableDate(repeatEndDate, nameof(repeatEndDate));
        if (end is { } last && due is { } first && last < first)
        {
            throw new McpFieldException("repeatEndDate", "repeatEndDate must be on or after dueDate.");
        }

        return end;
    }

    private static string? EmptyToNull(string? value) => value is not null && value.Length == 0 ? null : value;
}
