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
            // Direct delete commands for matching items
            foreach (var h in snapshot.Habits.Where(h => Matches(h.Title, h.Notes, h.Tags, searchTarget)).Take(6))
            {
                results.Add(new CommandItem(
                    Id: $"direct-delete-habit-{h.Id}",
                    Title: Loc.Board["Delete habit: {0}", h.Title],
                    Subtitle: Loc.Board["Permanently delete this habit"],
                    Category: DeleteItemsCategory,
                    Icon: Icons.Material.Filled.Delete,
                    IsDanger: true,
                    Action: () => DeleteItemAsync(h)));
            }

            foreach (var d in snapshot.Dailies.Where(d => Matches(d.Title, d.Notes, d.Tags, searchTarget)).Take(6))
            {
                results.Add(new CommandItem(
                    Id: $"direct-delete-daily-{d.Id}",
                    Title: Loc.Board["Delete daily: {0}", d.Title],
                    Subtitle: Loc.Board["Permanently delete this daily"],
                    Category: DeleteItemsCategory,
                    Icon: Icons.Material.Filled.Delete,
                    IsDanger: true,
                    Action: () => DeleteItemAsync(d)));
            }

            foreach (var t in snapshot.Todos.Where(t => Matches(t.Title, t.Notes, t.Tags, searchTarget)).Take(6))
            {
                results.Add(new CommandItem(
                    Id: $"direct-delete-todo-{t.Id}",
                    Title: Loc.Board["Delete to-do: {0}", t.Title],
                    Subtitle: Loc.Board["Permanently delete this to-do"],
                    Category: DeleteItemsCategory,
                    Icon: Icons.Material.Filled.Delete,
                    IsDanger: true,
                    Action: () => DeleteItemAsync(t)));
            }

            return results;
        }
        return null;
    }

    public void AddItemMatchCommands(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        AddHabitMatches(q, snapshot, results);
        AddDailyMatches(q, snapshot, results);
        AddTodoMatches(q, snapshot, results);
    }

    private void AddHabitMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        // Normal search: Habits
        var matchingHabits = snapshot.Habits
            .Where(h => Matches(h.Title, h.Notes, h.Tags, q))
            .Take(6);

        foreach (var h in matchingHabits)
        {
            results.Add(new CommandItem(
                Id: $"habit-{h.Id}",
                Title: h.Title,
                Subtitle: Loc.Board["Habit, +{0}, -{1}", h.Counter, h.NegativeCounter],
                Category: CommandPaletteCategories.Habits,
                Icon: Icons.Material.Filled.Repeat,
                PrimaryAction: async () =>
                {
                    _close();
                    await _boardData.IncrementHabitPlusAsync(h.Id);
                    await _notifyRefresh();
                    await _notifier.NotifyAsync(Loc.Board["Logged '{0}'.", h.Title], Severity.Success);
                },
                ChildrenProvider: () => Task.FromResult(GetHabitSubActions(h))));
        }
    }

    private void AddDailyMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        // Dailies
        var matchingDailies = snapshot.Dailies
            .Where(d => Matches(d.Title, d.Notes, d.Tags, q))
            .Take(6);

        foreach (var d in matchingDailies)
        {
            var isDone = d.IsCompleted;
            results.Add(new CommandItem(
                Id: $"daily-{d.Id}",
                Title: d.Title,
                Subtitle: isDone ? Loc.Board["Daily, completed today, streak: {0}", d.Counter] : Loc.Board["Daily, streak: {0}", d.Counter],
                Category: CommandPaletteCategories.Dailies,
                Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
                PrimaryAction: async () =>
                {
                    _close();
                    await _boardData.ToggleItemAsync(BoardSection.Daily, d.Id);
                    await _notifyRefresh();
                    await _notifier.NotifyAsync(isDone ? Loc.Board["Reopened '{0}'.", d.Title] : Loc.Board["Completed '{0}'.", d.Title], Severity.Success);
                },
                ChildrenProvider: () => Task.FromResult(GetDailySubActions(d, isDone)),
                IsUrgent: !isDone));
        }
    }

    private void AddTodoMatches(string q, BoardSnapshot snapshot, List<CommandItem> results)
    {
        // To-dos
        var matchingTodos = snapshot.Todos
            .Where(t => Matches(t.Title, t.Notes, t.Tags, q))
            .Take(6);

        foreach (var t in matchingTodos)
        {
            results.Add(new CommandItem(
                Id: $"todo-{t.Id}",
                Title: t.Title,
                Subtitle: Loc.Board["To-do, {0}", DescribeTodoStatus(t)],
                Category: CommandPaletteCategories.Todos,
                Icon: t.IsCompleted ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CheckBoxOutlineBlank,
                PrimaryAction: async () =>
                {
                    _close();
                    await _boardData.ToggleItemAsync(BoardSection.Todo, t.Id);
                    await _notifyRefresh();
                    await _notifier.NotifyAsync(t.IsCompleted ? Loc.Board["Reopened '{0}'.", t.Title] : Loc.Board["Completed '{0}'.", t.Title], Severity.Success);
                },
                ChildrenProvider: () => Task.FromResult(GetTodoSubActions(t)),
                IsUrgent: !t.IsCompleted && t.TodoDueDate.HasValue));
        }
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
                items.Add(new CommandItem(
                    Id: $"manage-habit-{h.Id}",
                    Title: h.Title,
                    Subtitle: Loc.Board["Habit, +{0}, -{1}", h.Counter, h.NegativeCounter],
                    Category: CommandPaletteCategories.Habits,
                    Icon: Icons.Material.Filled.Repeat,
                    ChildrenProvider: () => Task.FromResult(GetHabitSubActions(h))));
            }

            foreach (var d in snapshot.Dailies)
            {
                var isDone = d.IsCompleted;
                items.Add(new CommandItem(
                    Id: $"manage-daily-{d.Id}",
                    Title: d.Title,
                    Subtitle: isDone ? Loc.Board["Daily, completed today, streak: {0}", d.Counter] : Loc.Board["Daily, streak: {0}", d.Counter],
                    Category: CommandPaletteCategories.Dailies,
                    Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
                    ChildrenProvider: () => Task.FromResult(GetDailySubActions(d, isDone))));
            }

            foreach (var t in snapshot.Todos)
            {
                items.Add(new CommandItem(
                    Id: $"manage-todo-{t.Id}",
                    Title: t.Title,
                    Subtitle: Loc.Board["To-do, {0}", DescribeTodoStatus(t)],
                    Category: CommandPaletteCategories.Todos,
                    Icon: t.IsCompleted ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CheckBoxOutlineBlank,
                    ChildrenProvider: () => Task.FromResult(GetTodoSubActions(t)),
                IsUrgent: !t.IsCompleted && t.TodoDueDate.HasValue));
            }
        }
        catch
        {
            // Best effort.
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
