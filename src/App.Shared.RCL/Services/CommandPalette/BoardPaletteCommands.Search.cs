using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Search matches, direct delete intent, and the manage-items browser.</summary>
internal sealed partial class BoardPaletteCommands
{
    public List<CommandItem>? TryBuildDeleteCommands(string q, BoardSnapshot snapshot)
    {
        var results = new List<CommandItem>();
        // Direct delete intent detection: "delete <item>", "del <item>", "remove <item>"
        var isDeleteIntent = false;
        var searchTarget = q;
        if (q.StartsWith("delete ", StringComparison.OrdinalIgnoreCase) ||
            q.StartsWith("remove ", StringComparison.OrdinalIgnoreCase))
        {
            isDeleteIntent = true;
            searchTarget = q[7..].Trim();
        }
        else if (q.StartsWith("del ", StringComparison.OrdinalIgnoreCase))
        {
            isDeleteIntent = true;
            searchTarget = q[4..].Trim();
        }

        if (isDeleteIntent && !string.IsNullOrWhiteSpace(searchTarget))
        {
            AddDirectDeleteCommands(results, snapshot.Habits, searchTarget, "direct-delete-habit",
                h => Loc.Board["Delete habit: {0}", h.Title], Loc.Board["Permanently delete this habit"]);
            AddDirectDeleteCommands(results, snapshot.Dailies, searchTarget, "direct-delete-daily",
                d => Loc.Board["Delete daily: {0}", d.Title], Loc.Board["Permanently delete this daily"]);
            AddDirectDeleteCommands(results, snapshot.Todos, searchTarget, "direct-delete-todo",
                t => Loc.Board["Delete to-do: {0}", t.Title], Loc.Board["Permanently delete this to-do"]);
            return results;
        }
        return null;
    }

    private void AddDirectDeleteCommands<T>(
        List<CommandItem> results,
        IEnumerable<T> items,
        string searchTarget,
        string idPrefix,
        Func<T, string> title,
        string subtitle)
        where T : BoardItem
    {
        foreach (var item in items.Where(i => Matches(i.Title, i.Notes, i.Tags, searchTarget)).Take(6))
        {
            results.Add(new CommandItem(
                Id: $"{idPrefix}-{item.Id}",
                Title: title(item),
                Subtitle: subtitle,
                Category: DeleteItemsCategory,
                Icon: Icons.Material.Filled.Delete,
                IsDanger: true,
                Action: () => DeleteItemAsync(item)));
        }
    }

    public void AddItemMatchCommands(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        AddHabitMatches(q, snapshot, results);
        AddDailyMatches(q, snapshot, results);
        AddTodoMatches(q, snapshot, results);
    }

    private void AddHabitMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        foreach (var h in snapshot.Habits.Where(h => Matches(h.Title, h.Notes, h.Tags, q)).Take(6))
        {
            results.Add(BuildHabitCommand(h, "habit", withActions: true));
        }
    }

    private void AddDailyMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        foreach (var d in snapshot.Dailies.Where(d => Matches(d.Title, d.Notes, d.Tags, q)).Take(6))
        {
            results.Add(BuildDailyCommand(d, "daily", withActions: true));
        }
    }

    private void AddTodoMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        foreach (var t in snapshot.Todos.Where(t => Matches(t.Title, t.Notes, t.Tags, q)).Take(6))
        {
            results.Add(BuildTodoCommand(t, "todo", withActions: true));
        }
    }

    private CommandItem BuildHabitCommand(HabitItem h, string idPrefix, bool withActions)
    {
        Func<Task>? primaryAction = withActions
            ? async () =>
            {
                _close();
                await _boardData.IncrementHabitPlusAsync(h.Id);
                await _notifyRefresh();
                await _notifier.NotifyAsync(Loc.Board["Logged '{0}'.", h.Title], Severity.Success);
            }
            : null;

        return new CommandItem(
            Id: $"{idPrefix}-{h.Id}",
            Title: h.Title,
            Subtitle: Loc.Board["Habit, +{0}, -{1}", h.Counter, h.NegativeCounter],
            Category: CommandPaletteCategories.Habits,
            Icon: Icons.Material.Filled.Repeat,
            PrimaryAction: primaryAction,
            ChildrenProvider: () => Task.FromResult(GetHabitSubActions(h)),
            Tags: withActions ? BoardTagUtil.ParseTags(h.Tags).ToList() : null);
    }

    private CommandItem BuildDailyCommand(DailyItem d, string idPrefix, bool withActions)
    {
        var isDone = d.IsCompleted;
        Func<Task>? primaryAction = withActions
            ? async () =>
            {
                _close();
                await _boardData.ToggleItemAsync(BoardSection.Daily, d.Id);
                await _notifyRefresh();
                await _notifier.NotifyAsync(isDone ? Loc.Board["Reopened '{0}'.", d.Title] : Loc.Board["Completed '{0}'.", d.Title], Severity.Success);
            }
            : null;

        return new CommandItem(
            Id: $"{idPrefix}-{d.Id}",
            Title: d.Title,
            Subtitle: isDone ? Loc.Board["Daily, completed today, streak: {0}", d.Counter] : Loc.Board["Daily, streak: {0}", d.Counter],
            Category: CommandPaletteCategories.Dailies,
            Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
            PrimaryAction: primaryAction,
            ChildrenProvider: () => Task.FromResult(GetDailySubActions(d, isDone)),
            IsUrgent: withActions && !isDone,
            Tags: withActions ? BoardTagUtil.ParseTags(d.Tags).ToList() : null);
    }

    private CommandItem BuildTodoCommand(TodoItem t, string idPrefix, bool withActions)
    {
        Func<Task>? primaryAction = withActions
            ? async () =>
            {
                _close();
                await _boardData.ToggleItemAsync(BoardSection.Todo, t.Id);
                await _notifyRefresh();
                await _notifier.NotifyAsync(t.IsCompleted ? Loc.Board["Reopened '{0}'.", t.Title] : Loc.Board["Completed '{0}'.", t.Title], Severity.Success);
            }
            : null;

        return new CommandItem(
            Id: $"{idPrefix}-{t.Id}",
            Title: t.Title,
            Subtitle: Loc.Board["To-do, {0}", DescribeTodoStatus(t)],
            Category: CommandPaletteCategories.Todos,
            Icon: t.IsCompleted ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CheckBoxOutlineBlank,
            PrimaryAction: primaryAction,
            ChildrenProvider: () => Task.FromResult(GetTodoSubActions(t)),
            IsUrgent: !t.IsCompleted && t.TodoDueDate.HasValue,
            Tags: withActions ? BoardTagUtil.ParseTags(t.Tags).ToList() : null);
    }

    private static string DescribeTodoStatus(TodoItem todo)
    {
        if (todo.IsCompleted)
        {
            return Loc.Board["Completed"];
        }

        if (todo.TodoDueDate.HasValue)
        {
            return Loc.Board["Due {0}", todo.TodoDueDate.Value.ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture)];
        }

        return Loc.Board["Open"];
    }

    private async Task<List<CommandItem>> GetManageItemsSubActionsAsync()
    {
        var items = new List<CommandItem>();
        try
        {
            var snapshot = await _boardData.GetSnapshotAsync();

            foreach (var h in snapshot.Habits)
            {
                items.Add(BuildHabitCommand(h, "manage-habit", withActions: false));
            }

            foreach (var d in snapshot.Dailies)
            {
                items.Add(BuildDailyCommand(d, "manage-daily", withActions: false));
            }

            foreach (var t in snapshot.Todos)
            {
                items.Add(BuildTodoCommand(t, "manage-todo", withActions: false));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't load board. Try again."], Severity.Error);
        }

        return items;
    }

    private static bool Matches(string title, string? notes, string? tags, string query)
    {
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (notes is not null && notes.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (tags is not null && tags.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }
}
