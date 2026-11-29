using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Creates a quick-add item and applies its parsed tags and due date. The command palette,
///     board columns, and Upcoming share this path, so the section rules live in one place.
/// </summary>
public static class BoardQuickAdd
{
    /// <param name="itemId">Optional client-generated id used by the optimistic board column.</param>
    /// <param name="defaultDueDate">Due date to use for a to-do when the input did not set one.</param>
    public static async Task<BoardItem> CreateWithDetailsAsync(
        IBoardDataService board,
        BoardSection section,
        string title,
        string? tags,
        DateOnly? dueDate,
        Guid? itemId = null,
        DateOnly? defaultDueDate = null)
    {
        var created = await board.CreateItemAsync(section, title, itemId);
        var hasTags = !string.IsNullOrWhiteSpace(tags);
        var due = dueDate ?? defaultDueDate;
        if (!hasTags && !due.HasValue)
        {
            return created;
        }

        try
        {
            switch (section)
            {
                case BoardSection.Habit when hasTags:
                    await board.UpdateHabitAsync(created.Id, UpdateHabitArgs.From(created) with { Tags = tags });
                    break;
                case BoardSection.Daily when hasTags:
                    await board.UpdateDailyAsync(created.Id, UpdateDailyArgs.From(created) with { Tags = tags });
                    break;
                case BoardSection.Todo:
                    await board.UpdateTodoAsync(created.Id, UpdateTodoArgs.From(created) with
                    {
                        Tags = hasTags ? tags : created.Tags,
                        DueDate = due ?? created.TodoDueDate
                    });
                    break;
            }
        }
        catch
        {
            // The item exists. Tag and due-date enrichment is best effort.
        }

        return created;
    }
}
