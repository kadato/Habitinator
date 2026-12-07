using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Undo, redo, history, single delete, and the bulk delete and archive commands.</summary>
internal sealed partial class BoardPaletteCommands
{
    private const string TodoSingular = "to-do";
    private const string TodoPlural = "to-dos";

    public async Task UndoAsync()
    {
        _close();
        if (_undo.CanUndo)
        {
            await _undo.UndoAsync();
            await _notifyRefresh();
        }
        else
        {
            await _notifier.NotifyAsync(Loc.Board["Nothing to undo."], Severity.Info);
        }
    }

    public async Task RedoAsync()
    {
        _close();
        if (_undo.CanRedo)
        {
            await _undo.RedoAsync();
            await _notifyRefresh();
        }
        else
        {
            await _notifier.NotifyAsync(Loc.Board["Nothing to redo."], Severity.Info);
        }
    }

    public async Task ShowHistoryAsync()
    {
        _close();

        var parameters = new DialogParameters<HistoryDialog>
        {
            { x => x.OnChanged, _notifyRefresh }
        };

        var dialog = await _dialogs.ShowAsync<HistoryDialog>(string.Empty, parameters, DialogDefaults.Wide);
        await dialog.Result;
    }

    public async Task DeleteItemAsync(BoardItem item)
    {
        _close();
        await TryNotifyAsync(async () =>
        {
            await _boardData.DeleteItemAsync(item.Section, item.Id);
            await _notifyRefresh();
        }, Loc.Board["Couldn't delete item."]);
    }

    private async Task<bool> TryNotifyAsync(Func<Task> work, string errorMessage)
    {
        try
        {
            await work();
            return true;
        }
        catch
        {
            await _notifier.NotifyAsync(errorMessage, Severity.Error);
            return false;
        }
    }

    public async Task DeleteCompletedTodosAsync()
    {
        _close();
        await TryNotifyAsync(DeleteCompletedTodosCoreAsync, Loc.Board["Couldn't delete to-dos."]);
    }

    private async Task DeleteCompletedTodosCoreAsync()
    {
        var completed = await GetCompletedTodosAsync(Loc.Board["No completed to-dos to delete."]);
        if (completed is null)
        {
            return;
        }

        var deleted = await DeleteEachTodoAsync(completed);
        await _notifyRefresh();
        await NotifyDeletedTodosAsync(deleted, completed.Count);
    }

    private async Task<int> DeleteEachTodoAsync(List<TodoItem> todos)
    {
        var deleted = 0;
        using (_undo.BeginBatch(Loc.Board["Delete {0} done to-dos", todos.Count]))
        {
            foreach (var todo in todos)
            {
                var success = await _boardData.DeleteItemAsync(BoardSection.Todo, todo.Id);
                if (success)
                {
                    deleted++;
                }
            }
        }

        return deleted;
    }

    private async Task NotifyDeletedTodosAsync(int deleted, int total)
    {
        if (deleted < total)
        {
            var itemWord = total == 1 ? Loc.Common[TodoSingular] : Loc.Common[TodoPlural];
            await _notifier.NotifyAsync(Loc.Board["Removed {0} of {1} {2}. Some could not be deleted.", deleted, total, itemWord], Severity.Warning);
            return;
        }

        var completedWord = deleted == 1 ? Loc.Common[TodoSingular] : Loc.Common[TodoPlural];
        await _notifier.NotifyAsync(Loc.Board["Deleted {0} completed {1}.", deleted, completedWord], Severity.Success);
    }

    public async Task ArchiveCompletedTodosAsync()
    {
        _close();
        await TryNotifyAsync(ArchiveCompletedTodosCoreAsync, Loc.Board["Couldn't archive."]);
    }

    private async Task ArchiveCompletedTodosCoreAsync()
    {
        var completed = await GetCompletedTodosAsync(Loc.Board["No completed to-dos to archive."]);
        if (completed is null)
        {
            return;
        }

        var archived = await ArchiveEachTodoAsync(completed);
        await _notifyRefresh();
        await NotifyArchivedTodosAsync(archived, completed.Count);
    }

    private async Task<int> ArchiveEachTodoAsync(List<TodoItem> todos)
    {
        var archived = 0;
        using (_undo.BeginBatch(Loc.Board["Archive {0} done to-dos", todos.Count]))
        {
            foreach (var todo in todos)
            {
                var result = await _boardData.ArchiveItemAsync(BoardSection.Todo, todo.Id);
                archived += result is not null ? 1 : 0;
            }
        }

        return archived;
    }

    private async Task NotifyArchivedTodosAsync(int archived, int total)
    {
        if (archived < total)
        {
            var itemWord = total == 1 ? Loc.Common[TodoSingular] : Loc.Common[TodoPlural];
            await _notifier.NotifyAsync(Loc.Board["Archived {0} of {1} {2}. Some could not be archived.", archived, total, itemWord], Severity.Warning);
            return;
        }

        var completedWord = archived == 1 ? Loc.Common[TodoSingular] : Loc.Common[TodoPlural];
        await _notifier.NotifyAsync(Loc.Board["Archived {0} completed {1}.", archived, completedWord], Severity.Success);
    }

    /// <summary>Returns the completed to-dos and notifies the user when there are none.</summary>
    private async Task<List<TodoItem>?> GetCompletedTodosAsync(string emptyMessage)
    {
        var snapshot = await _boardData.GetSnapshotAsync();
        var completed = snapshot.Todos.Where(t => t.IsCompleted).ToList();
        if (completed.Count == 0)
        {
            await _notifier.NotifyAsync(emptyMessage, Severity.Info);
            return null;
        }

        return completed;
    }
}
