using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Per-item sub-actions for habits, dailies, and to-dos, plus the Ask AI shortcut.</summary>
internal sealed partial class BoardPaletteCommands
{
    private List<CommandItem> GetHabitSubActions(BoardItem h)
    {
        var actions = new List<CommandItem>
        {
            new(
                Id: $"habit-{h.Id}-plus",
                Title: "+1 Increment count",
                Subtitle: "Log positive completion",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Add,
                Action: async () =>
                {
                    _close();
                    await _boardData.IncrementHabitPlusAsync(h.Id);
                    await _notifyRefresh();
                },
                Keywords: ["plus", "increment", "+1", KwAdd]),
            new(
                Id: $"habit-{h.Id}-minus",
                Title: "-1 Decrement count",
                Subtitle: "Log setback count",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Remove,
                Action: async () =>
                {
                    _close();
                    await _boardData.IncrementHabitMinusAsync(h.Id);
                    await _notifyRefresh();
                },
                Keywords: ["minus", "decrement", "-1", "subtract"]),
            new(
                Id: $"habit-{h.Id}-reset",
                Title: "Reset counters",
                Subtitle: "Set positive and negative counters back to 0",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.RestartAlt,
                Action: async () =>
                {
                    _close();
                    await _boardData.UpdateHabitAsync(h.Id, UpdateHabitArgs.From(h) with { Counter = 0, NegativeCounter = 0 });
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Counters for '{h.Title}' reset to 0.", Severity.Info);
                },
                Keywords: ["reset", "clear", "zero"]),
            new(
                Id: $"habit-{h.Id}-timer",
                Title: "Start focus timer on this habit",
                Subtitle: StartTimerSubtitle,
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Timer,
                Action: () =>
                {
                    _close();
                    _startTimerOn("Habit", h.Title, h.Id);
                    return Task.CompletedTask;
                },
                Keywords: [KwTimer, KwStart, KwFocus, KwStopwatch]),
            new(
                Id: $"habit-{h.Id}-edit",
                Title: "Edit habit details",
                Subtitle: "Open editor for title, notes, and checklist",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Edit,
                Action: async () =>
                {
                    _close();
                    var parameters = new DialogParameters<EditHabitDialog> { { x => x.Item, h } };
                    var dialog = await _dialogs.ShowAsync<EditHabitDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
                    await dialog.Result;
                    await _notifyRefresh();
                },
                Keywords: [KwEdit, KwRename, KwChange, "modify", KwNotes, KwChecklist]),
            new(
                Id: $"habit-{h.Id}-archive",
                Title: "Archive habit",
                Subtitle: MoveToArchiveSubtitle,
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Archive,
                Action: async () =>
                {
                    _close();
                    await _boardData.ArchiveItemAsync(BoardSection.Habit, h.Id);
                    await _notifyRefresh();
                },
                Keywords: [KwArchive, KwHide]),
            new(
                Id: $"habit-{h.Id}-delete",
                Title: "Delete habit",
                Subtitle: "Permanently delete this habit",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Delete,
                IsDanger: true,
                Action: () => DeleteItemAsync(BoardSection.Habit, h.Id),
                Keywords: [KwDelete, KwRemove, KwTrash, KwDestroy])
        };
        if (BuildAskAiForItem(BoardSection.Habit, h.Id, h.Title) is { } askAi)
        {
            actions.Add(askAi);
        }

        return actions;
    }

    private List<CommandItem> GetDailySubActions(BoardItem d, bool isDone)
    {
        var actions = new List<CommandItem>
        {
            new(
                Id: $"daily-{d.Id}-toggle",
                Title: isDone ? "Unmark completed" : "Mark completed today",
                Subtitle: isDone ? "Reopen this daily for today" : "Record daily streak progression",
                Category: ActionsCategory,
                Icon: isDone ? Icons.Material.Filled.RadioButtonUnchecked : Icons.Material.Filled.CheckCircle,
                Action: async () =>
                {
                    _close();
                    await _boardData.ToggleItemAsync(BoardSection.Daily, d.Id);
                    await _notifyRefresh();
                },
                Keywords: ["toggle", KwDone, KwComplete, "check"]),
            new(
                Id: $"daily-{d.Id}-yesterday",
                Title: "Mark completed for yesterday",
                Subtitle: "Backdate completion to yesterday",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.History,
                Action: async () =>
                {
                    _close();
                    var yesterday = GetLocalToday().AddDays(-1);
                    await _boardData.CompleteDailyForDateAsync(d.Id, yesterday);
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Marked '{d.Title}' completed for yesterday.", Severity.Success);
                },
                Keywords: ["yesterday", "retro", "backdate", KwComplete]),
            new(
                Id: $"daily-{d.Id}-heatmap",
                Title: "View completion heatmap",
                Subtitle: "Show historical completions and streak calendar",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.CalendarMonth,
                Action: async () =>
                {
                    _close();
                    var parameters = new DialogParameters<DailyHeatmapDialog>
                    {
                        { x => x.BoardItemId, d.Id },
                        { x => x.Title, d.Title }
                    };
                    await _dialogs.ShowAsync<DailyHeatmapDialog>(string.Empty, parameters, DialogDefaults.Wide);
                },
                Keywords: ["heatmap", "history", "streak", "calendar", "stats"]),
            new(
                Id: $"daily-{d.Id}-timer",
                Title: "Start focus timer on this daily",
                Subtitle: StartTimerSubtitle,
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Timer,
                Action: () =>
                {
                    _close();
                    _startTimerOn("Daily", d.Title, d.Id);
                    return Task.CompletedTask;
                },
                Keywords: [KwTimer, KwStart, KwFocus, KwStopwatch]),
            new(
                Id: $"daily-{d.Id}-edit",
                Title: "Edit daily details",
                Subtitle: "Open editor for schedule, checklist, and repeat settings",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Edit,
                Action: async () =>
                {
                    _close();
                    var parameters = new DialogParameters<EditDailyDialog> { { x => x.Item, d } };
                    var dialog = await _dialogs.ShowAsync<EditDailyDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
                    await dialog.Result;
                    await _notifyRefresh();
                },
                Keywords: [KwEdit, KwRename, KwChange, "schedule", "repeat", KwNotes, KwChecklist]),
            new(
                Id: $"daily-{d.Id}-archive",
                Title: "Archive daily",
                Subtitle: MoveToArchiveSubtitle,
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Archive,
                Action: async () =>
                {
                    _close();
                    await _boardData.ArchiveItemAsync(BoardSection.Daily, d.Id);
                    await _notifyRefresh();
                },
                Keywords: [KwArchive, KwHide]),
            new(
                Id: $"daily-{d.Id}-delete",
                Title: "Delete daily",
                Subtitle: "Permanently delete this daily",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Delete,
                IsDanger: true,
                Action: () => DeleteItemAsync(BoardSection.Daily, d.Id),
                Keywords: [KwDelete, KwRemove, KwTrash, KwDestroy])
        };

        if (!d.IsCompleted && DailySchedule.IsDueOnDate(d, GetLocalToday()))
        {
            actions.Insert(1, new CommandItem(
                Id: $"daily-{d.Id}-postpone",
                Title: "Delay to tomorrow",
                Subtitle: "Move today's occurrence to tomorrow",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Schedule,
                Action: async () =>
                {
                    _close();
                    var tomorrow = GetLocalToday().AddDays(1);
                    await _boardData.PostponeDailyAsync(d.Id, tomorrow);
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Delayed '{d.Title}' to tomorrow.", Severity.Success);
                },
                Keywords: ["delay", "postpone", "tomorrow", "snooze", "skip"]));
        }

        if (BuildAskAiForItem(BoardSection.Daily, d.Id, d.Title) is { } askDaily)
        {
            actions.Add(askDaily);
        }

        return actions;
    }

    private List<CommandItem> GetTodoSubActions(BoardItem t)
    {
        var actions = new List<CommandItem>
        {
            new(
                Id: $"todo-{t.Id}-toggle",
                Title: t.IsCompleted ? "Mark as incomplete" : "Mark as done",
                Subtitle: t.IsCompleted ? "Reopen this to-do" : "Complete task",
                Category: ActionsCategory,
                Icon: t.IsCompleted ? Icons.Material.Filled.RadioButtonUnchecked : Icons.Material.Filled.CheckCircle,
                Action: async () =>
                {
                    _close();
                    await _boardData.ToggleItemAsync(BoardSection.Todo, t.Id);
                    await _notifyRefresh();
                },
                Keywords: ["toggle", KwDone, KwComplete, "finish", "reopen"]),
            new(
                Id: $"todo-{t.Id}-due-today",
                Title: "Set due date to today",
                Subtitle: "Set deadline to today",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Today,
                Action: async () =>
                {
                    _close();
                    var today = GetLocalToday();
                    await _boardData.UpdateTodoAsync(t.Id, UpdateTodoArgs.From(t) with { DueDate = today });
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Due date for '{t.Title}' set to today.", Severity.Success);
                },
                Keywords: ["due", "today", "deadline", "date"]),
            new(
                Id: $"todo-{t.Id}-due-tomorrow",
                Title: "Set due date to tomorrow",
                Subtitle: "Set deadline to tomorrow",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.Event,
                Action: async () =>
                {
                    _close();
                    var tomorrow = GetLocalToday().AddDays(1);
                    await _boardData.UpdateTodoAsync(t.Id, UpdateTodoArgs.From(t) with { DueDate = tomorrow });
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Due date for '{t.Title}' set to tomorrow.", Severity.Success);
                },
                Keywords: ["due", "tomorrow", "deadline", "date"])
        };

        if (t.TodoDueDate.HasValue)
        {
            actions.Add(new(
                Id: $"todo-{t.Id}-clear-due",
                Title: "Clear due date",
                Subtitle: $"Remove deadline, currently {t.TodoDueDate.Value:MMM d}",
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.EventBusy,
                Action: async () =>
                {
                    _close();
                    await _boardData.UpdateTodoAsync(t.Id, UpdateTodoArgs.From(t) with { DueDate = null });
                    await _notifyRefresh();
                    await _notifier.NotifyAsync($"Cleared due date for '{t.Title}'.", Severity.Info);
                },
                Keywords: ["clear due", "remove deadline", "no date"]));
        }

        actions.Add(new(
            Id: $"todo-{t.Id}-timer",
            Title: "Start focus timer on this to-do",
            Subtitle: StartTimerSubtitle,
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Timer,
            Action: () =>
            {
                _close();
                _startTimerOn("Todo", t.Title, t.Id);
                return Task.CompletedTask;
            },
            Keywords: [KwTimer, KwStart, KwFocus, KwStopwatch]));

        actions.Add(new(
            Id: $"todo-{t.Id}-edit",
            Title: "Edit to-do details",
            Subtitle: "Open editor for title, notes, and checklist",
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Edit,
            Action: async () =>
            {
                _close();
                var parameters = new DialogParameters<EditTodoDialog> { { x => x.Item, t } };
                var dialog = await _dialogs.ShowAsync<EditTodoDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
                await dialog.Result;
                await _notifyRefresh();
            },
            Keywords: [KwEdit, KwRename, KwChange, "modify", KwNotes, KwChecklist]));

        actions.Add(new(
            Id: $"todo-{t.Id}-archive",
            Title: "Archive to-do",
            Subtitle: MoveToArchiveSubtitle,
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Archive,
            Action: async () =>
            {
                _close();
                await _boardData.ArchiveItemAsync(BoardSection.Todo, t.Id);
                await _notifyRefresh();
            },
            Keywords: [KwArchive, KwHide]));

        actions.Add(new(
            Id: $"todo-{t.Id}-delete",
            Title: "Delete to-do",
            Subtitle: "Permanently delete this to-do",
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Delete,
            IsDanger: true,
            Action: () => DeleteItemAsync(BoardSection.Todo, t.Id),
            Keywords: [KwDelete, KwRemove, KwTrash, KwDestroy]));

        if (BuildAskAiForItem(BoardSection.Todo, t.Id, t.Title) is { } askTodo)
        {
            actions.Add(askTodo);
        }

        return actions;
    }

    private CommandItem? BuildAskAiForItem(BoardSection section, Guid id, string title)
    {
        if (_uiSession is null)
        {
            return null;
        }

        var truncated = title.Length <= 40 ? title : string.Concat(title.AsSpan(0, 39).ToString(), "…");
        return new CommandItem(
            Id: $"{section}-{id}-ask-ai",
            Title: $"Ask AI about \"{truncated}\"",
            Subtitle: "Open the assistant with this item in context",
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.SmartToy,
            Action: () =>
            {
                _close();
                _uiSession.PendingAiPrompt = $"Help me with my {section} '{title}' (ID: {id}).";
                _uiSession.SetAiDrawer(true);
                return Task.CompletedTask;
            },
            Keywords: ["ai", "ask", "assistant", "help", "coach"]);
    }
}
