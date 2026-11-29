using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Item creation flows: quick add parsing, the editor dialog, and pruning unchanged items.</summary>
internal sealed partial class BoardPaletteCommands
{
    public async Task CreateItemAsync(BoardSection section)
    {
        if (_isCreatingItem)
        {
            return;
        }

        _isCreatingItem = true;
        _close();
        try
        {
            var item = await _boardData.CreateItemAsync(section, GetDefaultTitle(section));
            await _notifyRefresh();
            if (item is not null)
            {
                await ShowCreateDialogAsync(section, item);
                await PruneUnchangedItemAsync(section, item);
                await _notifyRefresh();
            }
        }
        catch
        {
            await _notifier.NotifyAsync("Couldn't create item.", Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    public async Task CreateItemWithTitleAsync(BoardSection section, string title)
    {
        if (_isCreatingItem)
        {
            return;
        }

        var clean = title.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            await CreateItemAsync(section);
            return;
        }

        // Extract inline tags like "#evening" and a simple "due tomorrow|today|yyyy-MM-dd" hint.
        var (parsedTitle, tags, dueDate) = ParseInlineTitle(clean, GetLocalToday());
        _isCreatingItem = true;
        _close();
        try
        {
            var item = await BoardQuickAdd.CreateWithDetailsAsync(_boardData, section, parsedTitle, tags, dueDate);

            await _notifyRefresh();
            var dueSuffix = dueDate.HasValue ? $" (Due: {dueDate.Value:yyyy-MM-dd})" : "";
            await _notifier.NotifyAsync($"Added {section}: '{item.Title}'{dueSuffix}.", Severity.Success);
        }
        catch
        {
            await _notifier.NotifyAsync("Couldn't create item.", Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    internal static (string Title, string? Tags, DateOnly? DueDate) ParseInlineTitle(string input, DateOnly? today = null) =>
        BoardQuickAddParser.ParseInlineTitle(input, today);

    private static string GetDefaultTitle(BoardSection section) =>
        section switch
        {
            BoardSection.Habit => "New Habit",
            BoardSection.Daily => "New Daily",
            BoardSection.Todo => "New To-do",
            _ => "New Item"
        };

    private async Task ShowCreateDialogAsync(BoardSection section, BoardItem item)
    {
        var options = DialogDefaults.SmallEditor;
        var dialog = section switch
        {
            BoardSection.Habit => await _dialogs.ShowAsync<EditHabitDialog>(
                string.Empty, new DialogParameters<EditHabitDialog> { { x => x.Item, item } }, options),
            BoardSection.Daily => await _dialogs.ShowAsync<EditDailyDialog>(
                string.Empty, new DialogParameters<EditDailyDialog> { { x => x.Item, item } }, options),
            _ => await _dialogs.ShowAsync<EditTodoDialog>(
                string.Empty, new DialogParameters<EditTodoDialog> { { x => x.Item, item } }, options)
        };

        var result = await dialog.Result;
        await HandleCreateDialogResultAsync(section, item, result);
    }

    private async Task HandleCreateDialogResultAsync(BoardSection section, BoardItem item, DialogResult? result)
    {
        if (result is not { Canceled: false, Data: not null })
        {
            return;
        }

        EditDialogAction? action = result.Data switch
        {
            EditHabitDialogResult h => h.Action,
            EditDailyDialogResult d => d.Action,
            EditTodoDialogResult t => t.Action,
            _ => null
        };

        if (action == EditDialogAction.Archive)
        {
            await _boardData.ArchiveItemAsync(section, item.Id);
        }
        else if (action == EditDialogAction.Delete)
        {
            await _boardData.DeleteItemAsync(section, item.Id);
        }
    }

    private async Task PruneUnchangedItemAsync(BoardSection section, BoardItem item)
    {
        var current = await _boardData.GetItemAsync(item.Id);
        if (current is not null && current == item)
        {
            await _boardData.DeleteItemAsync(section, item.Id);
        }
    }
}
