using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Undo, redo, history, single delete, and the bulk delete and archive commands.</summary>
internal sealed partial class BoardPaletteCommands
{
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
        await TryNotifyAsync(async () =>
        {
            var snapshot = await _boardData.GetSnapshotAsync();
            var completed = snapshot.Todos.Where(t => t.IsCompleted).ToList();
            if (completed.Count == 0)
            {
                await _notifier.NotifyAsync(Loc.Board["No completed to-dos to delete."], Severity.Info);
                return;
            }

            var deleted = 0;
            using (_undo.BeginBatch(Loc.Board["Delete {0} done to-dos", completed.Count]))
            {
                foreach (var todo in completed)
                {
                    var success = await _boardData.DeleteItemAsync(BoardSection.Todo, todo.Id);
                    if (success)
                    {
                        deleted++;
                    }
                }
            }

            await _notifyRefresh();
            if (deleted < completed.Count)
            {
                var itemWord = completed.Count == 1 ? Loc.Common["to-do"] : Loc.Common["to-dos"];
                await _notifier.NotifyAsync(Loc.Board["Removed {0} of {1} {2}. Some could not be deleted.", deleted, completed.Count, itemWord], Severity.Warning);
            }
            else
            {
                var itemWord = deleted == 1 ? Loc.Common["to-do"] : Loc.Common["to-dos"];
                await _notifier.NotifyAsync(Loc.Board["Deleted {0} completed {1}.", deleted, itemWord], Severity.Success);
            }
        }, Loc.Board["Couldn't delete to-dos."]);
    }

    public async Task ArchiveCompletedTodosAsync()
    {
        _close();
        await TryNotifyAsync(async () =>
        {
            var snapshot = await _boardData.GetSnapshotAsync();
            var completed = snapshot.Todos.Where(t => t.IsCompleted).ToList();
            if (completed.Count == 0)
            {
                await _notifier.NotifyAsync(Loc.Board["No completed to-dos to archive."], Severity.Info);
                return;
            }

            var archived = 0;
            using (_undo.BeginBatch(Loc.Board["Archive {0} done to-dos", completed.Count]))
            {
                foreach (var todo in completed)
                {
                    var result = await _boardData.ArchiveItemAsync(BoardSection.Todo, todo.Id);
                    if (result is not null)
                    {
                        archived++;
                    }
                }
            }

            await _notifyRefresh();
            if (archived < completed.Count)
            {
                var itemWord = completed.Count == 1 ? Loc.Common["to-do"] : Loc.Common["to-dos"];
                await _notifier.NotifyAsync(Loc.Board["Archived {0} of {1} {2}. Some could not be archived.", archived, completed.Count, itemWord], Severity.Warning);
            }
            else
            {
                var itemWord = archived == 1 ? Loc.Common["to-do"] : Loc.Common["to-dos"];
                await _notifier.NotifyAsync(Loc.Board["Archived {0} completed {1}.", archived, itemWord], Severity.Success);
            }
        }, Loc.Board["Couldn't archive."]);
    }
}
