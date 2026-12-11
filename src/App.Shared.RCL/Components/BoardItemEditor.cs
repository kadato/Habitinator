using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>Opens the habit, daily, or to-do editor and routes archive and delete results.</summary>
internal sealed class BoardItemEditor(
    IDialogService dialogs,
    Func<BoardItem, Task> archive,
    Func<BoardItem, Task> delete,
    Func<Task> refresh)
{
    internal static string GetDefaultTitle(BoardSection section) => section switch
    {
        BoardSection.Habit => Loc.Board["New habit"],
        BoardSection.Daily => Loc.Board["New daily"],
        BoardSection.Todo => Loc.Board["New to-do"],
        _ => Loc.Board["New Item"]
    };

    public async Task OpenAsync(BoardItem item)
    {
        var result = await ShowForItemAsync(dialogs, item);
        if (result is { Canceled: false, Data: not null } && ExtractAction(result.Data) is { } action)
        {
            await HandleResultAsync(item, action);
            return;
        }

        await refresh();
    }

    /// <summary>
    ///     Opens the editor for a new unsaved draft item so nothing is persisted until the user
    ///     enters a non-empty title.
    /// </summary>
    internal static async Task<bool> CreateAndEditAsync(
        IDialogService dialogs,
        IBoardDataService boardData,
        BoardSection section)
    {
        var draftId = Guid.NewGuid();
        BoardItem draft = section switch
        {
            BoardSection.Habit => new HabitItem { Id = draftId, Title = string.Empty },
            BoardSection.Daily => new DailyItem { Id = draftId, Title = string.Empty },
            _ => new TodoItem { Id = draftId, Title = string.Empty }
        };

        var result = await ShowForItemAsync(dialogs, draft, isCreate: true);
        if (result is { Canceled: false, Data: not null } && ExtractAction(result.Data) is { } action)
        {
            if (action == EditDialogAction.Archive)
            {
                await boardData.ArchiveItemAsync(section, draftId);
            }
            else if (action == EditDialogAction.Delete)
            {
                await boardData.DeleteItemAsync(section, draftId);
            }
        }

        return await boardData.GetItemAsync(draftId) is not null;
    }

    internal static async Task EditAndPruneCreatedAsync(
        IDialogService dialogs,
        IBoardDataService boardData,
        BoardItem item,
        bool pruneUnchanged = true)
    {
        var result = await ShowForItemAsync(dialogs, item);
        if (result is { Canceled: false, Data: not null })
        {
            var action = ExtractAction(result.Data);
            if (action == EditDialogAction.Archive)
            {
                await boardData.ArchiveItemAsync(item.Section, item.Id);
            }
            else if (action == EditDialogAction.Delete
                     && await ConfirmDeleteAsync(dialogs, item.Title))
            {
                await boardData.DeleteItemAsync(item.Section, item.Id);
            }
        }

        if (pruneUnchanged)
        {
            var current = await boardData.GetItemAsync(item.Id);
            if (current is not null && current == item)
            {
                await boardData.DeleteItemAsync(item.Section, item.Id);
            }
        }
    }

    private static async Task<DialogResult?> ShowForItemAsync(
        IDialogService dialogs,
        BoardItem item,
        bool isCreate = false)
    {
        var options = DialogDefaults.SmallEditor;
        var dialog = item switch
        {
            HabitItem habit => await dialogs.ShowAsync<EditHabitDialog>(
                string.Empty,
                new DialogParameters<EditHabitDialog> { { x => x.Item, habit }, { x => x.IsCreate, isCreate } },
                options),
            DailyItem daily => await dialogs.ShowAsync<EditDailyDialog>(
                string.Empty,
                new DialogParameters<EditDailyDialog> { { x => x.Item, daily }, { x => x.IsCreate, isCreate } },
                options),
            TodoItem todo => await dialogs.ShowAsync<EditTodoDialog>(
                string.Empty,
                new DialogParameters<EditTodoDialog> { { x => x.Item, todo }, { x => x.IsCreate, isCreate } },
                options),
            _ => null
        };

        return dialog is null ? null : await dialog.Result;
    }

    private static EditDialogAction? ExtractAction(object data) => data switch
    {
        EditHabitDialogResult h => h.Action,
        EditDailyDialogResult d => d.Action,
        EditTodoDialogResult t => t.Action,
        _ => null
    };

    /// <summary>
    ///     The one delete guardrail, shared by the card menu and the editor paths.
    ///     Bulk deletes already confirm. A single delete now confirms the same way,
    ///     names the item, and tells the user about the undo that follows.
    /// </summary>
    internal static async Task<bool> ConfirmDeleteAsync(IDialogService dialogs, string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? Loc.Board["this item"] : title.Trim();
        var confirmed = await dialogs.ShowMessageBoxAsync(
            Loc.Board["Delete {0}?", name],
            Loc.Board["This permanently removes the item. You can undo it right after."],
            Loc.Board["Delete"],
            null,
            Loc.Board["Cancel"]);
        return confirmed == true;
    }

    private Task HandleResultAsync(BoardItem item, EditDialogAction action) =>
        action switch
        {
            EditDialogAction.Archive => archive(item),
            EditDialogAction.Delete => delete(item),
            _ => refresh()
        };
}
