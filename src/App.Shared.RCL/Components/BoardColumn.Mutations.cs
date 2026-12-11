#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class BoardColumn
{
    /// <summary>
    ///     One card action entry point. The card passes an action instead of a lambda per
    ///     action, so a parent render allocates one callback per item, not one per action.
    /// </summary>
    private Task DispatchItemActionAsync(BoardItem item, BoardItemAction action) =>
        action switch
        {
            BoardItemAction.HabitUp => HabitUpAsync(item),
            BoardItemAction.HabitDown => HabitDownAsync(item),
            BoardItemAction.Toggle => ToggleAsync(item),
            BoardItemAction.OpenEditor => OpenItemEditorAsync(item),
            BoardItemAction.MoveUp => MoveUpAsync(item),
            BoardItemAction.MoveDown => MoveDownAsync(item),
            BoardItemAction.MoveToTop => MoveToTopAsync(item),
            BoardItemAction.MoveToBottom => MoveToBottomAsync(item),
            BoardItemAction.Delete => DeleteAsync(item.Id, item.Title),
            BoardItemAction.Postpone => PostponeDailyAsync(item),
            BoardItemAction.DelayTodo => DelayTodoAsync(item),
            BoardItemAction.SkipToday => SkipTodayAsync(item),
            BoardItemAction.StartFocus => StartFocusAsync(item),
            BoardItemAction.ToggleSelection => OnToggleSelection.InvokeAsync(item),
            _ => Task.CompletedTask
        };

    private string _draft = string.Empty;
    private bool _draftError;
    private bool _isAdding;
    private string? _duplicateExistingTitle;
    private bool _duplicateConfirmed;
    private BoardItemEditor? _editor;

    private void ClearDraftError()
    {
        _draftError = false;
        _duplicateExistingTitle = null;
        _duplicateConfirmed = false;
    }

    private string GetAddHint() => Section == BoardSection.Todo
        ? Loc.Board["Use #health for a tag and due:tomorrow for a date."]
        : Loc.Board["Use #health for a tag."];

    private async Task SetChecklistItemDoneAsync(BoardItem item, Guid lineId, bool done)
    {
        var today = BoardToday();
        var rows = DailyChecklistJson.Parse(item.ChecklistJson);
        List<DailyChecklistItem> list = [.. rows];
        var i = list.FindIndex(x => x.Id == lineId);
        if (i < 0 || list[i].IsDone == done)
        {
            return;
        }

        // A checked daily subtask stores the local day in DoneOn. BoardItemMapper uses that
        // day to decide whether the check belongs to the current cycle.
        var doneOn = list[i].DoneOn;
        if (Section == BoardSection.Daily)
        {
            doneOn = done ? today : null;
        }

        list[i] = list[i] with { IsDone = done, DoneOn = doneOn };
        var json = DailyChecklistJson.Serialize(list);
        if (json is null)
        {
            return;
        }

        var optimistic = item with { ChecklistJson = json };
        Func<Task> mutation;
        if (item is DailyItem daily)
        {
            mutation = () => BoardData.UpdateDailyAsync(
                item.Id,
                UpdateDailyArgs.From(daily) with { ChecklistJson = json });
        }
        else if (item is TodoItem todo)
        {
            mutation = () => BoardData.UpdateTodoAsync(
                item.Id,
                UpdateTodoArgs.From(todo) with { ChecklistJson = json });
        }
        else if (item is HabitItem habit)
        {
            mutation = () => BoardData.UpdateHabitAsync(
                item.Id,
                UpdateHabitArgs.From(habit) with { ChecklistJson = json });
        }
        else
        {
            return;
        }

        await ApplyOverrideAsync(item.Id, optimistic, mutation);
    }

    private async Task OnDraftKeyAsync(KeyboardEventArgs e)
    {
        if (e.Key is not "Enter" and not "NumpadEnter")
        {
            return;
        }

        await AddFromDraftAsync();
    }

    private async Task AddFromDraftAsync()
    {
        if (_isAdding)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_draft))
        {
            _draftError = true;
            return;
        }

        _isAdding = true;
        try
        {
            _draftError = false;
            var rawTitle = _draft.Trim();
            var (title, tags, dueDate, priority) = BoardQuickAddParser.ParseInlineTitle(rawTitle, BoardToday());
            if (!_duplicateConfirmed)
            {
                var existing = Items.FirstOrDefault(i => BoardTitleSimilarity.IsSimilar(i.Title, title));
                if (existing is not null)
                {
                    _duplicateExistingTitle = existing.Title;
                    return;
                }
            }

            _duplicateExistingTitle = null;
            _duplicateConfirmed = false;
            var newId = Guid.NewGuid();
            var todoDueDate = Section == BoardSection.Todo ? dueDate : null;
            BoardItem tempItem = Section switch
            {
                BoardSection.Habit => new HabitItem
                {
                    Id = newId,
                    Title = title,
                    Tags = tags,
                    Priority = priority,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    SortOrder = GetInitialSortOrderForOptimisticCreation()
                },
                BoardSection.Daily => new DailyItem
                {
                    Id = newId,
                    Title = title,
                    Tags = tags,
                    Priority = priority,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    SortOrder = GetInitialSortOrderForOptimisticCreation()
                },
                _ => new TodoItem
                {
                    Id = newId,
                    Title = title,
                    Tags = tags,
                    Priority = priority,
                    TodoDueDate = todoDueDate,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                    SortOrder = GetInitialSortOrderForOptimisticCreation()
                }
            };
            _draft = string.Empty;

            using var undoBatch = UndoService.BeginBatch(Loc.Board["Added \"{0}\"", title]);
            await ApplyCreationAsync(newId, tempItem, async () =>
            {
                await BoardQuickAdd.CreateWithDetailsAsync(BoardData, Section, title, tags, todoDueDate, newId, priority: priority);
            });
        }
        finally
        {
            _isAdding = false;
        }
    }

    private async Task CreateDuplicateAnywayAsync()
    {
        _duplicateConfirmed = true;
        _duplicateExistingTitle = null;
        await AddFromDraftAsync();
    }

    private void CancelDuplicate()
    {
        _duplicateExistingTitle = null;
        _duplicateConfirmed = false;
    }

    private async Task StartFocusAsync(BoardItem item)
    {
        if (TimerService.IsRunning)
        {
            await Notifier.NotifyAsync(Loc.Board["A focus session is already running."], Severity.Info);
            return;
        }

        TimerService.SelectTarget(Section.ToString(), item.Title, item.Id);
        TimerService.Start();
        await Notifier.NotifyAsync(Loc.Board["Focusing on '{0}'.", item.Title], Severity.Success);
    }

    private async Task SkipTodayAsync(BoardItem item)
    {
        if (item is not DailyItem daily)
        {
            return;
        }

        var today = BoardToday();
        var optimistic = daily with { IsCompleted = false, DailySkippedOn = today };
        if (await ApplyOverrideAsync(item.Id, optimistic, () => BoardData.SkipDailyForDateAsync(item.Id, today)))
        {
            await Notifier.NotifyAsync(Loc.Board["Skipped '{0}'. The streak is safe.", item.Title], Severity.Success);
        }
    }

    private Task HabitUpAsync(BoardItem item)
    {
        if (item is not HabitItem habit)
        {
            return Task.CompletedTask;
        }

        var optimistic = habit with { Counter = habit.Counter + 1 };
        return ApplyOverrideAsync(item.Id, optimistic, () => BoardData.IncrementHabitPlusAsync(item.Id));
    }

    private Task HabitDownAsync(BoardItem item)
    {
        if (item is not HabitItem habit)
        {
            return Task.CompletedTask;
        }

        var optimistic = habit with { NegativeCounter = habit.NegativeCounter + 1 };
        return ApplyOverrideAsync(item.Id, optimistic, () => BoardData.IncrementHabitMinusAsync(item.Id));
    }

    private Task ToggleAsync(BoardItem item)
    {
        var today = BoardToday();
        if (item is TodoItem todo)
        {
            TodoItem toggledTodo;
            if (TodoRepeatSchedule.RollForwardDueDate(
                    todo.IsCompleted,
                    todo.TodoDueDate,
                    todo.TodoRepeat,
                    todo.TodoRepeatInterval,
                    todo.TodoLastCompletedOn,
                    todo.TodoRepeatEndDate,
                    today,
                    todo.TodoRepeatAnchorDay) is { } nextDue)
            {
                // Matches LocalFirstBoardDataService.OutboxPatches.ApplyLocalToggle.
                // Rolling forward resets completion and advances to the next occurrence, then flips.
                toggledTodo = todo with
                {
                    IsCompleted = true,
                    TodoDueDate = nextDue,
                    TodoLastCompletedOn = today
                };
            }
            else
            {
                var nextCompleted = !todo.IsCompleted;
                toggledTodo = todo with
                {
                    IsCompleted = nextCompleted,
                    TodoLastCompletedOn = nextCompleted ? today : null
                };
            }

            return ApplyOverrideAsync(item.Id, toggledTodo, () => BoardData.ToggleItemAsync(Section, item.Id));
        }

        if (item is not DailyItem daily)
        {
            return Task.CompletedTask;
        }

        var (lastCompleted, isCompleted) = DailySchedule.ToggleForToday(
            daily.DailyLastCompletedOn, daily.IsCompleted, today);
        var optimistic = daily with
        {
            IsCompleted = isCompleted,
            DailyLastCompletedOn = lastCompleted,
            DailyPostponedUntil = null,
            DailyPostponedFrom = null,
            DailySkippedOn = null
        };
        return ApplyOverrideAsync(item.Id, optimistic, () => BoardData.ToggleItemAsync(Section, item.Id));
    }

    private async Task PostponeDailyAsync(BoardItem item)
    {
        if (item is not DailyItem daily)
        {
            return;
        }

        var today = BoardToday();
        var tomorrow = today.AddDays(1);
        var from = daily.DailyPostponedUntil == today
            ? daily.DailyPostponedFrom ?? today.AddDays(-1)
            : today;
        var optimistic = daily with
        {
            DailyPostponedUntil = tomorrow,
            DailyPostponedFrom = from,
            IsCompleted = false
        };
        if (await ApplyOverrideAsync(item.Id, optimistic, () => BoardData.PostponeDailyAsync(item.Id, tomorrow)))
        {
            await Notifier.NotifyAsync(Loc.Board["Delayed '{0}' to tomorrow.", item.Title], Severity.Success);
        }
    }

    private Task DelayTodoAsync(BoardItem item)
    {
        if (item is not TodoItem todo)
        {
            return Task.CompletedTask;
        }

        var tomorrow = BoardToday().AddDays(1);
        var optimistic = todo with { TodoDueDate = tomorrow };
        return ApplyOverrideAsync(
            item.Id,
            optimistic,
            () => BoardData.UpdateTodoAsync(item.Id, UpdateTodoArgs.From(todo).WithDueDate(tomorrow)));
    }

    private Task OpenItemEditorAsync(BoardItem item)
    {
        _editor ??= new BoardItemEditor(DialogService, ArchiveItemAsync, DeleteItemAsync, () => OnChanged.InvokeAsync());
        return _editor.OpenAsync(item);
    }

    private Task ArchiveItemAsync(BoardItem item) =>
        ApplyDeletionAsync(item.Id, () => BoardData.ArchiveItemAsync(Section, item.Id), item.Title);

    private Task DeleteItemAsync(BoardItem item) => DeleteAsync(item.Id, item.Title);

    private async Task DeleteAsync(Guid id, string? title = null)
    {
        if (!await BoardItemEditor.ConfirmDeleteAsync(DialogService, title))
        {
            return;
        }

        await ApplyDeletionAsync(id, () => BoardData.DeleteItemAsync(Section, id), title);
    }

    private async Task DeleteAllDoneTodosAsync()
    {
        if (Section != BoardSection.Todo)
        {
            return;
        }

        List<TodoItem> toDelete = [.. EffectiveItems.OfType<TodoItem>().Where(x => x.IsCompleted)];
        if (toDelete.Count == 0)
        {
            return;
        }

        var confirmed = await DialogService.ShowMessageBoxAsync(
            Loc.Board["Delete all done to-dos?"],
            Loc.Board["This will remove {0}. You can undo this.", Loc.Board["{0} {1}", toDelete.Count, toDelete.Count == 1 ? Loc.Board["done to-do"] : Loc.Board["done to-dos"]]],
            Loc.Board["Delete all"],
            null,
            Loc.Board["Cancel"]);

        if (confirmed != true)
        {
            return;
        }

        var deletedCount = 0;
        var ids = toDelete.Select(item => item.Id).ToList();
        _optimisticDeletions.UnionWith(ids);

        InvalidateVisibleCache();
        StateHasChanged();
        try
        {
            using (UndoService.BeginBatch(Loc.Board["Delete {0} done to-dos", toDelete.Count]))
            {
                var refs = ids.Select(id => new BulkItemRef(BoardSection.Todo, id)).ToList();
                deletedCount = await BoardData.DeleteItemsAsync(refs);
            }

            if (deletedCount < toDelete.Count)
            {
                // Keep any surviving rows if the server rejected part of the batch.
                _optimisticDeletions.ExceptWith(ids);
                InvalidateVisibleCache();
            }

            await OnChanged.InvokeAsync();
            // Full success is covered by the batch undo toast for "Delete N done to-dos".
            if (deletedCount < toDelete.Count)
            {
                await Notifier.NotifyAsync(
                    Loc.Board["Removed {0} of {1} to-dos. Some to-dos stayed. Try again.", deletedCount, toDelete.Count],
                    Severity.Warning);
            }
        }
        catch (Exception)
        {
            _optimisticDeletions.ExceptWith(ids);

            InvalidateVisibleCache();
            StateHasChanged();
            await Notifier.NotifyAsync(Loc.Board["Couldn't delete. Try again."], Severity.Error);
        }
    }
}
