#pragma warning disable S2325, S6966, S3267, CA1859, S8949 // Selection helpers read board state, await each mutation, and call the dialog service; they are instance methods by design.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>
///     Bulk selection lives on the board, not in a column, so one action can cover items from
///     every section. Each action runs inside one undo batch.
/// </summary>
public partial class MainBoard
{
    private readonly HashSet<Guid> _selectedIds = [];
    private bool _selectionMode;

    private int SelectedCount => SelectedEntries().Count;

    private string SelectionLabel => $"{SelectedCount} selected";

    private IEnumerable<ColumnSpec> SelectAllColumns =>
        _isMobileViewport is true
            ? BoardColumns.Where(column => (int)column.Section == _mobileSectionIndex)
            : BoardColumns;

    private bool SelectAllDisabled =>
        !HasBoardItems()
        || SelectAllColumns.All(column => column.Items.All(item => _selectedIds.Contains(item.Id)));

    private bool CanBulkReschedule =>
        SelectedCount > 0 && SelectedEntries().All(item => item is TodoItem);

    private async Task StartSelection()
    {
        await CloseTagsMenuAsync();
        if (!HasBoardItems())
        {
            return;
        }

        _selectionMode = true;
        _selectedIds.Clear();
        StateHasChanged();
    }

    private void EndSelection()
    {
        _selectionMode = false;
        _selectedIds.Clear();
        StateHasChanged();
    }

    private void ToggleSelection(BoardItem item)
    {
        if (!_selectionMode)
        {
            return;
        }

        if (!_selectedIds.Remove(item.Id))
        {
            _selectedIds.Add(item.Id);
        }

        StateHasChanged();
    }

    private void SelectAllVisible()
    {
        foreach (var id in SelectAllColumns.SelectMany(column => column.Items).Select(item => item.Id))
        {
            _selectedIds.Add(id);
        }

        StateHasChanged();
    }

    /// <summary>
    ///     Drops ids that left the board during a sync, undo, or reload. Called after the board
    ///     lists change so the action bar never counts a row that is gone.
    /// </summary>
    private void PruneSelection()
    {
        if (!_selectionMode)
        {
            return;
        }

        if (!HasBoardItems())
        {
            EndSelection();
            return;
        }

        _selectedIds.RemoveWhere(id =>
            !Habits.Any(item => item.Id == id)
            && !Dailies.Any(item => item.Id == id)
            && !Todos.Any(item => item.Id == id));
    }

    /// <summary>
    ///     Resolves the selection against the full lists, not the filtered columns. Filters are
    ///     hidden while selecting, but a background change can still hide a selected row.
    /// </summary>
    private IReadOnlyList<BoardItem> SelectedEntries()
    {
        if (!_selectionMode || _selectedIds.Count == 0)
        {
            return [];
        }

        List<BoardItem> entries = [];
        AddSelected(entries, Habits);
        AddSelected(entries, Dailies);
        AddSelected(entries, Todos);
        return entries;
    }

    private void AddSelected(List<BoardItem> entries, IReadOnlyList<BoardItem> items)
    {
        entries.AddRange(items.Where(item => _selectedIds.Contains(item.Id)));
    }

    private static string ItemNoun(int count) => count == 1 ? "item" : "items";

    private async Task ArchiveSelectedAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
        {
            return;
        }

        var count = entries.Count;
        var noun = ItemNoun(count);
        var archived = 0;
        try
        {
            using (UndoService.BeginBatch($"Archive {count} {noun}"))
            {
                foreach (var item in entries)
                {
                    if (await BoardDataService.ArchiveItemAsync(item.Section, item.Id) is not null)
                    {
                        archived++;
                    }
                }
            }

            EndSelection();
            await OnBoardChanged();
            await Notifier.NotifyAsync(
                archived == count
                    ? $"Archived {count} {noun}."
                    : $"Archived {archived} of {count} {noun}. The rest could not be archived.",
                archived == count ? Severity.Success : Severity.Warning);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync("Couldn't archive the selected items. Try again.", Severity.Error);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
        {
            return;
        }

        var count = entries.Count;
        var noun = ItemNoun(count);
        var confirmed = await DialogService.ShowMessageBoxAsync(
            $"Delete {count} {noun}?",
            $"This removes {count} {noun} from the board. You can undo this.",
            "Delete",
            null,
            "Cancel");
        if (confirmed != true)
        {
            return;
        }

        var deleted = 0;
        try
        {
            using (UndoService.BeginBatch($"Delete {count} {noun}"))
            {
                foreach (var item in entries)
                {
                    if (await BoardDataService.DeleteItemAsync(item.Section, item.Id))
                    {
                        deleted++;
                    }
                }
            }

            EndSelection();
            await OnBoardChanged();
            await Notifier.NotifyAsync(
                deleted == count
                    ? $"Deleted {count} {noun}."
                    : $"Deleted {deleted} of {count} {noun}. The rest could not be deleted.",
                deleted == count ? Severity.Success : Severity.Warning);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync("Couldn't delete the selected items. Try again.", Severity.Error);
        }
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private async Task OpenBulkTagDialogAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
        {
            return;
        }

        var dialog = await DialogService.ShowAsync<BulkTagDialog>(
            string.Empty,
            new DialogParameters<BulkTagDialog>
            {
                { x => x.KnownTags, GetAllTagNamesForMenu() },
                { x => x.ItemCount, entries.Count }
            },
            DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is { Canceled: false, Data: BulkTagChoice choice })
        {
            await ApplyBulkTagsAsync(entries, choice);
        }
    }

    private async Task OpenBulkMoveDialogAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
        {
            return;
        }

        var dialog = await DialogService.ShowAsync<BulkMoveDialog>(
            string.Empty,
            new DialogParameters<BulkMoveDialog>
            {
                { x => x.ItemCount, entries.Count },
                { x => x.HabitCount, entries.Count(entry => entry.Section == BoardSection.Habit) },
                { x => x.DailyCount, entries.Count(entry => entry.Section == BoardSection.Daily) },
                { x => x.TodoCount, entries.Count(entry => entry.Section == BoardSection.Todo) }
            },
            DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is { Canceled: false, Data: BulkMoveChoice choice })
        {
            await MoveSelectedAsync(entries, choice.TargetSection);
        }
    }

    private async Task MoveSelectedAsync(IReadOnlyList<BoardItem> entries, BoardSection targetSection)
    {
        var movable = entries.Where(entry => entry.Section != targetSection).ToList();
        if (movable.Count == 0)
        {
            EndSelection();
            return;
        }

        var count = movable.Count;
        var noun = ItemNoun(count);
        var target = SectionName(targetSection);
        var moved = 0;
        try
        {
            using (UndoService.BeginBatch($"Move {count} {noun} to {target}"))
            {
                foreach (var item in movable)
                {
                    if (await BoardDataService.MoveItemAsync(item.Section, targetSection, item.Id) is not null)
                    {
                        moved++;
                    }
                }
            }

            EndSelection();
            await OnBoardChanged();
            await Notifier.NotifyAsync(
                moved == count
                    ? $"Moved {count} {noun} to {target}."
                    : $"Moved {moved} of {count} {noun} to {target}. The rest could not be moved.",
                moved == count ? Severity.Success : Severity.Warning);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync("Couldn't move the selected items. Try again.", Severity.Error);
        }
    }

    private static string SectionName(BoardSection section) => section switch
    {
        BoardSection.Habit => "habits",
        BoardSection.Daily => "dailies",
        _ => "to-dos"
    };

    private async Task ApplyBulkTagsAsync(
        IReadOnlyList<BoardItem> entries,
        BulkTagChoice choice)
    {
        var count = entries.Count;
        var noun = ItemNoun(count);
        var verb = choice.Mode == BulkTagMode.Add ? "Add tags to" : "Remove tags from";
        var changed = 0;
        var skipped = 0;
        try
        {
            using (UndoService.BeginBatch($"{verb} {count} {noun}"))
            {
                foreach (var item in entries)
                {
                    var tags = choice.Mode == BulkTagMode.Add
                        ? BoardTagUtil.Add(item.Tags, choice.Tags)
                        : BoardTagUtil.Remove(item.Tags, choice.Tags);
                    if (tags is not null && tags.Length > BoardTagUtil.MaxTagsLength)
                    {
                        skipped++;
                        continue;
                    }

                    if (string.Equals(tags, item.Tags, StringComparison.Ordinal))
                    {
                        skipped++;
                        continue;
                    }

                    if (await UpdateItemTagsAsync(item, tags))
                    {
                        changed++;
                    }
                    else
                    {
                        skipped++;
                    }
                }
            }

            EndSelection();
            await OnBoardChanged();
            await NotifyBulkTagResultAsync(choice.Mode, changed, skipped, noun);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync("Couldn't update the tags. Try again.", Severity.Error);
        }
    }

    private async Task<bool> UpdateItemTagsAsync(BoardItem item, string? tags)
    {
        var expected = item.ServerUpdatedAtUtc;
        switch (item)
        {
            case HabitItem habit:
                {
                    var updated = await BoardDataService.UpdateHabitAsync(
                        item.Id,
                        UpdateHabitArgs.From(habit) with { Tags = tags, ExpectedUpdatedAtUtc = expected });
                    return updated is not null;
                }
            case DailyItem daily:
                {
                    var updated = await BoardDataService.UpdateDailyAsync(
                        item.Id,
                        UpdateDailyArgs.From(daily) with { Tags = tags, ExpectedUpdatedAtUtc = expected });
                    return updated is not null;
                }
            case TodoItem todo:
                {
                    var updated = await BoardDataService.UpdateTodoAsync(
                        item.Id,
                        UpdateTodoArgs.From(todo) with { Tags = tags, ExpectedUpdatedAtUtc = expected });
                    return updated is not null;
                }
            default:
                return false;
        }
    }

    private async Task NotifyBulkTagResultAsync(BulkTagMode mode, int changed, int skipped, string noun)
    {
        if (changed == 0)
        {
            await Notifier.NotifyAsync(
                skipped > 0
                    ? "No tags changed. The selected items already match, or the tags are too long."
                    : "No tags changed.",
                Severity.Info);
            return;
        }

        var action = mode == BulkTagMode.Add ? "Tagged" : "Removed tags from";
        var message = $"{action} {changed} {noun}.";
        if (skipped > 0)
        {
            message += $" {skipped} stayed the same or could not be updated.";
        }

        await Notifier.NotifyAsync(message, skipped > 0 ? Severity.Warning : Severity.Success);
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2111",
        Justification = "MudBlazor creates the dialog from its Type. Every dialog class is rooted in TrimmerRoots.xml.")]
    private async Task OpenBulkDueDateDialogAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0 || entries.Any(entry => entry is not TodoItem))
        {
            return;
        }

        var dialog = await DialogService.ShowAsync<BulkDueDateDialog>(
            string.Empty,
            new DialogParameters<BulkDueDateDialog>
            {
                { x => x.ItemCount, entries.Count },
                { x => x.Today, UserDay.Today }
            },
            DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not { Canceled: false, Data: BulkDueDateChoice choice })
        {
            return;
        }

        var count = entries.Count;
        var noun = ItemNoun(count);
        var changed = 0;
        try
        {
            using (UndoService.BeginBatch($"Reschedule {count} {noun}"))
            {
                foreach (var item in entries)
                {
                    if (item is not TodoItem todo)
                    {
                        continue;
                    }

                    var updated = await BoardDataService.UpdateTodoAsync(
                        item.Id,
                        UpdateTodoArgs.From(todo).WithDueDate(choice.DueDate) with
                        {
                            ExpectedUpdatedAtUtc = item.ServerUpdatedAtUtc
                        });
                    if (updated is not null)
                    {
                        changed++;
                    }
                }
            }

            EndSelection();
            await OnBoardChanged();
            var todoNoun = count == 1 ? "to-do" : "to-dos";
            var target = changed == count
                ? $"on {count} {todoNoun}"
                : $"on {changed} of {count} {todoNoun}";
            var message = choice.DueDate is { } due
                ? $"Set the due date to {DateFormatService.Format(due)} {target}."
                : $"Cleared the due date {target}.";
            await Notifier.NotifyAsync(
                message,
                changed == count ? Severity.Success : Severity.Warning);
        }
        catch (Exception)
        {
            await Notifier.NotifyAsync("Couldn't reschedule the selected to-dos. Try again.", Severity.Error);
        }
    }
}
