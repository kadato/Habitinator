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
            await _notifier.NotifyAsync("Nothing to undo.", Severity.Info);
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
            await _notifier.NotifyAsync("Nothing to redo.", Severity.Info);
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
        }, "Couldn't delete item.");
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
                await _notifier.NotifyAsync("No completed to-dos to delete.", Severity.Info);
                return;
            }

            var deleted = 0;
            using (_undo.BeginBatch($"Delete {completed.Count} done to-dos"))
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
                var itemWord = completed.Count == 1 ? KwTodoDash : KwTodoDashes;
                await _notifier.NotifyAsync($"Removed {deleted} of {completed.Count} {itemWord}. Some could not be deleted.", Severity.Warning);
            }
            else
            {
                var itemWord = deleted == 1 ? KwTodoDash : KwTodoDashes;
                await _notifier.NotifyAsync($"Deleted {deleted} completed {itemWord}.", Severity.Success);
            }
        }, "Couldn't delete to-dos.");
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
                await _notifier.NotifyAsync("No completed to-dos to archive.", Severity.Info);
                return;
            }

            var archived = 0;
            using (_undo.BeginBatch($"Archive {completed.Count} done to-dos"))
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
                var itemWord = completed.Count == 1 ? KwTodoDash : KwTodoDashes;
                await _notifier.NotifyAsync($"Archived {archived} of {completed.Count} {itemWord}. Some could not be archived.", Severity.Warning);
            }
            else
            {
                var itemWord = archived == 1 ? KwTodoDash : KwTodoDashes;
                await _notifier.NotifyAsync($"Archived {archived} completed {itemWord}.", Severity.Success);
            }
        }, "Couldn't archive.");
    }
}
