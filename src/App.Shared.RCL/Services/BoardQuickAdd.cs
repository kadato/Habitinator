using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Creates a quick-add item and applies its parsed tags, due date, and priority. The command
///     palette, board columns, and Upcoming share this path, so the section rules live in one place.
/// </summary>
public static class BoardQuickAdd
{
    /// <param name="itemId">Optional client-generated id used by the optimistic board column.</param>
    /// <param name="defaultDueDate">Due date to use for a to-do when the input did not set one.</param>
    public static async Task<BoardItem> CreateWithDetailsAsync( // NOSONAR: public API. A parameter object would break existing callers.
        IBoardDataService board,
        BoardSection section,
        string title,
        string? tags,
        DateOnly? dueDate,
        Guid? itemId = null,
        DateOnly? defaultDueDate = null,
        BoardPriority priority = BoardPriority.None)
    {
        var created = await board.CreateItemAsync(section, title, itemId);
        var hasTags = !string.IsNullOrWhiteSpace(tags);
        var due = dueDate ?? defaultDueDate;
        var hasPriority = priority != BoardPriority.None;
        if (!hasTags && !due.HasValue && !hasPriority)
        {
            return created;
        }

        try
        {
            switch (created)
            {
                case HabitItem habit when section == BoardSection.Habit:
                    if (hasTags || hasPriority)
                    {
                        await board.UpdateHabitAsync(created.Id,
                            UpdateHabitArgs.From(habit) with { Tags = tags, Priority = priority });
                    }

                    break;
                case DailyItem daily when section == BoardSection.Daily:
                    if (hasTags || hasPriority)
                    {
                        await board.UpdateDailyAsync(created.Id,
                            UpdateDailyArgs.From(daily) with { Tags = tags, Priority = priority });
                    }

                    break;
                case TodoItem todo when section == BoardSection.Todo:
                    await board.UpdateTodoAsync(created.Id,
                        (UpdateTodoArgs.From(todo) with
                        {
                            Tags = hasTags ? tags : created.Tags,
                            Priority = priority
                        })
                        .WithDueDate(due ?? todo.TodoDueDate));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The item exists. Tag, due-date, and priority enrichment is best effort.
            System.Diagnostics.Debug.WriteLine($"Board quick-add enrichment failed: {ex}");
        }

        return created;
    }
}
