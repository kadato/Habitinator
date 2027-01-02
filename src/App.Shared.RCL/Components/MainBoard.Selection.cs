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

    private int SelectedCount =>
        !_selectionMode || _selectedIds.Count == 0
            ? 0
            : Habits.Count(item => _selectedIds.Contains(item.Id))
              + Dailies.Count(item => _selectedIds.Contains(item.Id))
              + Todos.Count(item => _selectedIds.Contains(item.Id));

    private string SelectionLabel => Loc.Board["{0} selected", SelectedCount];

    private IEnumerable<ColumnSpec> SelectAllColumns =>
        _isMobileViewport is true
            ? BoardColumns.Where(column => (int)column.Section == _mobileSectionIndex)
            : BoardColumns;

    private bool SelectAllDisabled =>
        !HasBoardItems()
        || SelectAllColumns.All(column => column.Items.All(item => _selectedIds.Contains(item.Id)));

    private bool CanBulkReschedule =>
        _selectionMode
        && _selectedIds.Count > 0
        && !Habits.Any(item => _selectedIds.Contains(item.Id))
        && !Dailies.Any(item => _selectedIds.Contains(item.Id))
        && Todos.Any(item => _selectedIds.Contains(item.Id));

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

    private static string ItemNoun(int count) => count == 1 ? Loc.Board["item"] : Loc.Board["items"];

    private async Task ArchiveSelectedAsync()
    {
        var entries = SelectedEntries();
        if (entries.Count == 0)
        {
            return;
        }

        var count = entries.Count;
        var noun = ItemNoun(count);
        var refs = entries.Select(item => new BulkItemRef(item.Section, item.Id)).ToList();
        var ids = entries.Select(item => item.Id).ToHashSet();
        await RunBulkActionAsync(
            Loc.Board["Archive {0} {1}", count, noun],
            () => RemoveItemsOptimistically(ids),
            async () =>
            {
                var archived = (await BoardDataService.ArchiveItemsAsync(refs)).Count;

                return (
                    archived == count
                        ? Loc.Board["Archived {0} {1}.", count, noun]
                        : Loc.Board["Archived {0} of {1} {2}. The rest could not be archived.", archived, count, noun],
                    archived == count ? Severity.Success : Severity.Warning);
            },
            Loc.Board["Couldn't archive the selected items. Try again."]);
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
            Loc.Board["Delete {0} {1}?", count, noun],
            Loc.Board["This removes {0} {1} from the board. You can undo this.", count, noun],
            Loc.Board["Delete"],
            null,
            Loc.Board["Cancel"]);
        if (confirmed is not true)
        {
            return;
        }

        var refs = entries.Select(item => new BulkItemRef(item.Section, item.Id)).ToList();
        var ids = entries.Select(item => item.Id).ToHashSet();
        await RunBulkActionAsync(
            Loc.Board["Delete {0} {1}", count, noun],
            () => RemoveItemsOptimistically(ids),
            async () =>
            {
                var deleted = await BoardDataService.DeleteItemsAsync(refs);

                return (
                    deleted == count
                        ? Loc.Board["Deleted {0} {1}.", count, noun]
                        : Loc.Board["Deleted {0} of {1} {2}. The rest could not be deleted.", deleted, count, noun],
                    deleted == count ? Severity.Success : Severity.Warning);
            },
            Loc.Board["Couldn't delete the selected items. Try again."]);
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
        var refs = movable.Select(item => new BulkItemRef(item.Section, item.Id)).ToList();
        var moveIds = movable.Select(item => item.Id).ToHashSet();
        await RunBulkActionAsync(
            Loc.Board["Move {0} {1} to {2}", count, noun, target],
            () => MoveItemsOptimistically(movable, moveIds, targetSection),
            async () =>
            {
                var moved = (await BoardDataService.MoveItemsAsync(refs, targetSection)).Count;

                return (
                    moved == count
                        ? Loc.Board["Moved {0} {1} to {2}.", count, noun, target]
                        : Loc.Board["Moved {0} of {1} {2} to {3}. The rest could not be moved.", moved, count, noun, target],
                    moved == count ? Severity.Success : Severity.Warning);
            },
            Loc.Board["Couldn't move the selected items. Try again."]);
    }

    private static string SectionName(BoardSection section) => section switch
    {
        BoardSection.Habit => Loc.Common["habits"],
        BoardSection.Daily => Loc.Common["dailies"],
        _ => Loc.Common["to-dos"]
    };

    private async Task ApplyBulkTagsAsync(
        IReadOnlyList<BoardItem> entries,
        BulkTagChoice choice)
    {
        var count = entries.Count;
        var noun = ItemNoun(count);
        var verb = choice.Mode == BulkTagMode.Add ? Loc.Board["Add tags to {0} {1}", count, noun] : Loc.Board["Remove tags from {0} {1}", count, noun];
        List<BulkItemTagUpdate> updates = [];
        var preSkipped = 0;
        foreach (var item in entries)
        {
            var tags = choice.Mode == BulkTagMode.Add
                ? BoardTagUtil.Add(item.Tags, choice.Tags)
                : BoardTagUtil.Remove(item.Tags, choice.Tags);
            if ((tags is not null && tags.Length > BoardTagUtil.MaxTagsLength)
                || string.Equals(tags, item.Tags, StringComparison.Ordinal))
            {
                preSkipped++;
                continue;
            }

            updates.Add(new BulkItemTagUpdate(item.Section, item.Id, tags));
        }

        var tagsById = updates.ToDictionary(u => u.ItemId, u => u.Tags);
        await RunBulkActionAsync(
            verb,
            () => ApplyTagsOptimistically(tagsById),
            async () =>
            {
                var changed = updates.Count == 0
                    ? 0
                    : (await BoardDataService.BulkUpdateTagsAsync(updates)).Count;
                var skipped = preSkipped + (updates.Count - changed);

                return FormatBulkTagResult(choice.Mode, changed, skipped, noun);
            },
            Loc.Board["Couldn't update the tags. Try again."]);
    }

    private static (string Message, Severity Severity) FormatBulkTagResult(BulkTagMode mode, int changed, int skipped, string noun)
    {
        if (changed == 0)
        {
            return (
                skipped > 0
                    ? Loc.Board["No tags changed. The selected items already match, or the tags are too long."]
                    : Loc.Board["No tags changed."],
                Severity.Info);
        }

        var message = mode == BulkTagMode.Add
            ? Loc.Board["Tagged {0} {1}.", changed, noun]
            : Loc.Board["Removed tags from {0} {1}.", changed, noun];
        if (skipped > 0)
        {
            message += " " + Loc.Board["{0} stayed the same or could not be updated.", skipped];
        }

        return (message, skipped > 0 ? Severity.Warning : Severity.Success);
    }

    private void RemoveItemsOptimistically(HashSet<Guid> ids)
    {
        Habits = [.. Habits.Where(h => !ids.Contains(h.Id))];
        Dailies = [.. Dailies.Where(d => !ids.Contains(d.Id))];
        Todos = [.. Todos.Where(t => !ids.Contains(t.Id))];
    }

    private void MoveItemsOptimistically(IReadOnlyList<BoardItem> movable, HashSet<Guid> moveIds, BoardSection targetSection)
    {
        var today = UserDay.Today;
        RemoveItemsOptimistically(moveIds);
        List<HabitItem> habits = [.. Habits];
        List<DailyItem> dailies = [.. Dailies];
        List<TodoItem> todos = [.. Todos];

        foreach (var item in movable)
        {
            BoardItem converted = targetSection switch
            {
                BoardSection.Habit => new HabitItem
                {
                    Id = item.Id,
                    Title = item.Title,
                    Notes = item.Notes,
                    Tags = item.Tags,
                    Priority = item.Priority,
                    ChecklistJson = item.ChecklistJson,
                    CreatedAtUtc = item.CreatedAtUtc,
                    SortOrder = item.SortOrder,
                    HabitPeriodStart = HabitResetSchedule.PeriodStartFor(today, HabitResetPeriod.Daily)
                },
                BoardSection.Daily => new DailyItem
                {
                    Id = item.Id,
                    Title = item.Title,
                    Notes = item.Notes,
                    Tags = item.Tags,
                    Priority = item.Priority,
                    ChecklistJson = item.ChecklistJson,
                    CreatedAtUtc = item.CreatedAtUtc,
                    SortOrder = item.SortOrder
                },
                _ => new TodoItem
                {
                    Id = item.Id,
                    Title = item.Title,
                    Notes = item.Notes,
                    Tags = item.Tags,
                    Priority = item.Priority,
                    ChecklistJson = item.ChecklistJson,
                    CreatedAtUtc = item.CreatedAtUtc,
                    SortOrder = item.SortOrder
                }
            };

            switch (converted)
            {
                case HabitItem h: habits.Add(h); break;
                case DailyItem d: dailies.Add(d); break;
                case TodoItem t: todos.Add(t); break;
            }
        }

        Habits = habits;
        Dailies = dailies;
        Todos = todos;
    }

    private void ApplyTagsOptimistically(Dictionary<Guid, string?> tagsById)
    {
        if (tagsById.Count == 0)
        {
            return;
        }

        Habits = [.. Habits.Select(h => tagsById.TryGetValue(h.Id, out var t) ? h with { Tags = t } : h)];
        Dailies = [.. Dailies.Select(d => tagsById.TryGetValue(d.Id, out var t) ? d with { Tags = t } : d)];
        Todos = [.. Todos.Select(todo => tagsById.TryGetValue(todo.Id, out var t) ? todo with { Tags = t } : todo)];
    }

    private void ApplyDueDateOptimistically(HashSet<Guid> todoIds, DateOnly? dueDate)
    {
        Todos = [.. Todos.Select(todo => todoIds.Contains(todo.Id) ? todo with { TodoDueDate = dueDate } : todo)];
    }

    private async Task RunBulkActionAsync(
        string batchTitle,
        Action applyOptimistic,
        Func<Task<(string Message, Severity Severity)>> executeAsync,
        string errorMessage)
    {
        var prevHabits = Habits;
        var prevDailies = Dailies;
        var prevTodos = Todos;

        _selectionMode = false;
        _selectedIds.Clear();
        applyOptimistic();
        MarkBoardListsChanged();
        PruneStaleFilterTags();
        RecomputeFilters();
        StateHasChanged();

        try
        {
            (string Message, Severity Severity) result;
            using (UndoService.BeginBatch(batchTitle))
            {
                result = await executeAsync();
            }

            await OnBoardChanged();
            await Notifier.NotifyAsync(result.Message, result.Severity);
        }
        catch (Exception)
        {
            Habits = prevHabits;
            Dailies = prevDailies;
            Todos = prevTodos;
            MarkBoardListsChanged();
            PruneStaleFilterTags();
            RecomputeFilters();
            StateHasChanged();
            await Notifier.NotifyAsync(errorMessage, Severity.Error);
        }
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

        var todos = entries.OfType<TodoItem>().ToList();
        var count = todos.Count;
        var noun = ItemNoun(count);
        var todoIds = todos.Select(t => t.Id).ToHashSet();
        await RunBulkActionAsync(
            Loc.Board["Reschedule {0} {1}", count, noun],
            () => ApplyDueDateOptimistically(todoIds, choice.DueDate),
            async () =>
            {
                var changed = (await BoardDataService.BulkUpdateTodoDueDatesAsync(todos, choice.DueDate)).Count;

                var todoNoun = count == 1 ? Loc.Common["to-do"] : Loc.Common["to-dos"];
                var target = changed == count
                    ? Loc.Board["on {0} {1}", count, todoNoun]
                    : Loc.Board["on {0} of {1} {2}", changed, count, todoNoun];
                var message = choice.DueDate is { } due
                    ? Loc.Board["Set the due date to {0} {1}.", DateFormatService.Format(due), target]
                    : Loc.Board["Cleared the due date {0}.", target];
                return (message, changed == count ? Severity.Success : Severity.Warning);
            },
            Loc.Board["Couldn't reschedule the selected to-dos. Try again."]);
    }
}
