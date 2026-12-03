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
                await ShowCreateDialogAsync(item);
                await PruneUnchangedItemAsync(item);
                await _notifyRefresh();
            }
        }
        catch
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't create item."], Severity.Error);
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

        // Extract inline tags like "#evening", a simple "due tomorrow|today|yyyy-MM-dd" hint, and a priority token.
        var (parsedTitle, tags, dueDate, priority) = ParseInlineTitle(clean, GetLocalToday());
        _isCreatingItem = true;
        _close();
        try
        {
            var item = await BoardQuickAdd.CreateWithDetailsAsync(_boardData, section, parsedTitle, tags, dueDate,
                priority: priority);

            await _notifyRefresh();
            var dueSuffix = dueDate.HasValue ? Loc.Board[" (Due: {0})", dueDate.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)] : "";
            var prioritySuffix = priority == BoardPriority.None ? "" : Loc.Board[" ({0} priority)", BoardPriorityRules.Label(priority)];
            await _notifier.NotifyAsync(Loc.Board["Added {0}: '{1}'{2}{3}.", SectionName(section), item.Title, dueSuffix, prioritySuffix], Severity.Success);
        }
        catch
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't create item."], Severity.Error);
        }
        finally
        {
            _isCreatingItem = false;
        }
    }

    internal static (string Title, string? Tags, DateOnly? DueDate, BoardPriority Priority) ParseInlineTitle(
        string input,
        DateOnly? today = null) =>
        BoardQuickAddParser.ParseInlineTitle(input, today);

    private static string SectionName(BoardSection section) =>
        section switch
        {
            BoardSection.Habit => Loc.Board["Habit"],
            BoardSection.Daily => Loc.Board["Daily"],
            BoardSection.Todo => Loc.Board["To-do"],
            _ => section.ToString()
        };

    private static string GetDefaultTitle(BoardSection section) =>
        section switch
        {
            BoardSection.Habit => "New Habit",
            BoardSection.Daily => "New Daily",
            BoardSection.Todo => "New To-do",
            _ => "New Item"
        };

    private async Task ShowCreateDialogAsync(BoardItem item)
    {
        var options = DialogDefaults.SmallEditor;
        var dialog = item switch
        {
            HabitItem habit => await _dialogs.ShowAsync<EditHabitDialog>(
                string.Empty, new DialogParameters<EditHabitDialog> { { x => x.Item, habit } }, options),
            DailyItem daily => await _dialogs.ShowAsync<EditDailyDialog>(
                string.Empty, new DialogParameters<EditDailyDialog> { { x => x.Item, daily } }, options),
            TodoItem todo => await _dialogs.ShowAsync<EditTodoDialog>(
                string.Empty, new DialogParameters<EditTodoDialog> { { x => x.Item, todo } }, options),
            _ => null
        };

        if (dialog is null)
        {
            return;
        }

        var result = await dialog.Result;
        await HandleCreateDialogResultAsync(item, result);
    }

    private async Task HandleCreateDialogResultAsync(BoardItem item, DialogResult? result)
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
            await _boardData.ArchiveItemAsync(item.Section, item.Id);
        }
        else if (action == EditDialogAction.Delete)
        {
            await _boardData.DeleteItemAsync(item.Section, item.Id);
        }
    }

    private async Task PruneUnchangedItemAsync(BoardItem item)
    {
        var current = await _boardData.GetItemAsync(item.Id);
        if (current is not null && current == item)
        {
            await _boardData.DeleteItemAsync(item.Section, item.Id);
        }
    }
}
