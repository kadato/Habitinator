#pragma warning disable S8949, S6966, IDE0028, IDE0042, CA1859
using System.Globalization;

using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components.Web;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class UpcomingPanel
{
    private static string TodoCompleteLabel(TodoItem todo) => Loc.Stats["Mark {0} complete", todo.Title];

    private bool IsBusy(Guid id) => _busy.Contains(id);

    private bool IsCheckedToday(DailyItem daily) =>
        DailySchedule.IsCompletedForToday(daily.DailyLastCompletedOn, daily.IsCompleted, _today);

    private string MoveOverdueLabel()
    {
        if (_bulkMoving)
        {
            return Loc.Stats["Moving…"];
        }

        return _overdue.Count == 1
            ? Loc.Stats["Move 1 to today"]
            : Loc.Stats["Move all {0} to today", _overdue.Count];
    }

    private async Task ToggleTodayAsync(DailyItem daily)
    {
        if (!_busy.Add(daily.Id))
        {
            return;
        }

        var (lastCompleted, isCompleted) = DailySchedule.ToggleForToday(
            daily.DailyLastCompletedOn, daily.IsCompleted, _today);
        var optimistic = daily with
        {
            IsCompleted = isCompleted,
            DailyLastCompletedOn = lastCompleted,
            DailyPostponedUntil = null,
            DailyPostponedFrom = null,
            DailySkippedOn = null
        };
        ApplyOptimisticItem(optimistic);

        try
        {
            await BoardData.ToggleItemAsync(BoardSection.Daily, daily.Id);
            await RefreshAsync();
        }
        catch (Exception)
        {
            // Restore only this item so concurrent mutations to other items are preserved.
            ApplyOptimisticItem(daily);
            await Notifier.NotifyAsync(Loc.Stats["Couldn't update daily. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(daily.Id);
        }
    }

    private async Task ToggleTodoAsync(TodoItem todo)
    {
        if (!_busy.Add(todo.Id))
        {
            return;
        }

        TodoItem optimistic;
        if (TodoRepeatSchedule.RollForwardDueDate(
                todo.IsCompleted,
                todo.TodoDueDate,
                todo.TodoRepeat,
                todo.TodoRepeatInterval,
                todo.TodoLastCompletedOn,
                todo.TodoRepeatEndDate,
                _today,
                todo.TodoRepeatAnchorDay) is { } nextDue)
        {
            optimistic = todo with
            {
                IsCompleted = true,
                TodoDueDate = nextDue,
                TodoLastCompletedOn = _today
            };
        }
        else
        {
            var nextCompleted = !todo.IsCompleted;
            optimistic = todo with
            {
                IsCompleted = nextCompleted,
                TodoLastCompletedOn = nextCompleted ? _today : null
            };
        }

        ApplyOptimisticItem(optimistic);

        try
        {
            await BoardData.ToggleItemAsync(BoardSection.Todo, todo.Id);
            await RefreshAsync();
        }
        catch (Exception)
        {
            ApplyOptimisticItem(todo);
            await Notifier.NotifyAsync(Loc.Stats["Couldn't update to-do. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(todo.Id);
        }
    }

    private async Task ShiftTodoAsync(TodoItem todo, int days)
    {
        if (todo.TodoDueDate is null)
        {
            return;
        }

        await MoveTodoToDateAsync(todo, todo.TodoDueDate.Value.AddDays(days));
    }

    private async Task MoveTodoToTodayAsync(TodoItem todo) => await MoveTodoToDateAsync(todo, _today);

    private async Task MoveTodoToDateAsync(TodoItem todo, DateOnly date)
    {
        if (!_busy.Add(todo.Id))
        {
            return;
        }

        ApplyOptimisticItem(todo with { TodoDueDate = date });

        try
        {
            var args = UpdateTodoArgs.From(todo).WithDueDate(date);
            await BoardData.UpdateTodoAsync(todo.Id, args);
            await RefreshAsync();
        }
        catch (Exception)
        {
            ApplyOptimisticItem(todo);
            await Notifier.NotifyAsync(Loc.Stats["Couldn't move to-do. Try again."], Severity.Error);
        }
        finally
        {
            _busy.Remove(todo.Id);
        }
    }

    private void ApplyOptimisticItem(DailyItem updated)
    {
        if (_snapshot is null)
        {
            return;
        }

        ApplySnapshot(_snapshot with
        {
            Dailies = [.. _snapshot.Dailies.Select(d => d.Id == updated.Id ? updated : d)]
        });
    }

    private void ApplyOptimisticItem(TodoItem updated)
    {
        if (_snapshot is null)
        {
            return;
        }

        ApplySnapshot(_snapshot with
        {
            Todos = [.. _snapshot.Todos.Select(t => t.Id == updated.Id ? updated : t)]
        });
    }

    private void OnMenuOpenChanged(Guid id, bool open)
    {
        if (open)
        {
            _openedMenus.Add(id);
        }
    }

    private async Task MoveOverdueToTodayAsync()
    {
        if (_bulkMoving || _overdue.Count == 0)
        {
            return;
        }
        var count = _overdue.Count;
        if (count > 3)
        {
            var confirmed = await Dialogs.ShowMessageBoxAsync(
                Loc.Stats["Move {0} overdue to-dos to today?", count],
                Loc.Stats["All selected to-dos become due today. You can still move the to-dos back one by one."],
                Loc.Stats["Move all"],
                null,
                Loc.Stats["Cancel"]);
            if (confirmed != true)
            {
                return;
            }
        }
        var overdueToMove = _overdue.ToList();
        var originalById = overdueToMove.ToDictionary(t => t.Id);
        _bulkMoving = true;
        if (_snapshot is not null && overdueToMove.Count > 0)
        {
            ApplySnapshot(_snapshot with
            {
                Todos = [.. _snapshot.Todos.Select(t => originalById.ContainsKey(t.Id) ? t with { TodoDueDate = _today } : t)]
            });
            StateHasChanged();
        }
        try
        {
            // One undo entry and one bulk local-store commit for the whole move.
            using (UndoService.BeginBatch(Loc.Stats["Moved {0} overdue to-dos to today", overdueToMove.Count]))
            {
                await BoardData.BulkUpdateTodoDueDatesAsync(overdueToMove, _today);
            }
            await RefreshAsync();
        }
        catch (Exception)
        {
            if (_snapshot is not null)
            {
                ApplySnapshot(_snapshot with
                {
                    Todos = [.. _snapshot.Todos.Select(t => originalById.TryGetValue(t.Id, out var orig) ? orig : t)]
                });
            }

            await Notifier.NotifyAsync(Loc.Stats["Couldn't move overdue. Try again."], Severity.Error);
        }
        finally
        {
            _bulkMoving = false;
        }
    }

    private async Task OpenTodoEditorAsync(TodoItem todo)
    {
        try
        {
            var parameters = new DialogParameters<EditTodoDialog> { { x => x.Item, todo } };
            var dialog = await Dialogs.ShowAsync<EditTodoDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
            var result = await dialog.Result;
            if (result is { Canceled: false, Data: EditTodoDialogResult edit }
                && edit.Action is EditDialogAction.Delete or EditDialogAction.Archive
                && _snapshot is not null)
            {
                ApplySnapshot(_snapshot with { Todos = [.. _snapshot.Todos.Where(t => t.Id != todo.Id)] });
                await RefreshAsync();
                return;
            }

            if (!BoardData.TryGetCachedSnapshot(out var cached) || !ReferenceEquals(cached, _snapshot))
            {
                await RefreshAsync();
            }
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't open editor."], Severity.Error);
        }
    }

    private async Task OpenDailyEditorAsync(DailyItem daily)
    {
        try
        {
            var parameters = new DialogParameters<EditDailyDialog> { { x => x.Item, daily } };
            var dialog = await Dialogs.ShowAsync<EditDailyDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
            var result = await dialog.Result;
            if (result is { Canceled: false, Data: EditDailyDialogResult edit }
                && edit.Action is EditDialogAction.Delete or EditDialogAction.Archive
                && _snapshot is not null)
            {
                ApplySnapshot(_snapshot with { Dailies = [.. _snapshot.Dailies.Where(d => d.Id != daily.Id)] });
                await RefreshAsync();
                return;
            }

            if (!BoardData.TryGetCachedSnapshot(out var cached) || !ReferenceEquals(cached, _snapshot))
            {
                await RefreshAsync();
            }
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync(Loc.Stats["Couldn't open editor."], Severity.Error);
        }
    }

    private async Task AddTodoQuickAsync()
    {
        if (_addingTodo)
        {
            return;
        }
        var rawTitle = _newTodoTitle.Trim();
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return;
        }
        var (title, tags, parsedDue, priority) = BoardQuickAddParser.ParseInlineTitle(rawTitle, _selected);
        var newId = Guid.NewGuid();
        var effectiveDue = parsedDue ?? _selected;
        var optimisticTodo = new TodoItem
        {
            Id = newId,
            Title = title,
            Tags = tags,
            Priority = priority,
            TodoDueDate = effectiveDue,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        _addingTodo = true;
        _newTodoTitle = string.Empty;
        if (_snapshot is not null)
        {
            ApplySnapshot(_snapshot with { Todos = [.. _snapshot.Todos, optimisticTodo] });
            StateHasChanged();
        }

        try
        {
            // Inline capture: the title is known upfront, so one create plus
            // the due-date patch produces exactly the row the user typed.
            // One batch so a single undo reverts the whole add.
            using (UndoService.BeginBatch(Loc.Stats["Added \"{0}\"", title]))
            {
                await BoardQuickAdd.CreateWithDetailsAsync(
                    BoardData,
                    BoardSection.Todo,
                    title,
                    tags,
                    parsedDue,
                    itemId: newId,
                    defaultDueDate: _selected,
                    priority: priority);
            }
            await RefreshAsync();
        }
        catch (Exception)
        {
            if (_snapshot is not null)
            {
                ApplySnapshot(_snapshot with { Todos = [.. _snapshot.Todos.Where(t => t.Id != newId)] });
            }

            if (string.IsNullOrEmpty(_newTodoTitle))
            {
                _newTodoTitle = rawTitle;
            }

            await Notifier.NotifyAsync(Loc.Stats["Couldn't add to-do. Try again."], Severity.Error);
        }
        finally
        {
            _addingTodo = false;
        }
    }

}
