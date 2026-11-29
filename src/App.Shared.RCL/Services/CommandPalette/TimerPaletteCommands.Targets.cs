using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>The session target and focus duration configuration submenus.</summary>
internal sealed partial class TimerPaletteCommands
{
    private async Task<List<CommandItem>> GetTimerTargetConfigurationCommandsAsync()
    {
        var items = new List<CommandItem>();
        try
        {
            if (_timer.TargetId is not null)
            {
                items.Add(new CommandItem(
                    Id: "target-config-clear",
                    Title: "Clear active target",
                    Subtitle: $"Remove current target '{_timer.TargetId}'",
                    Category: "Target",
                    Icon: Icons.Material.Filled.TimerOff,
                    Action: async () =>
                    {
                        _close();
                        _timer.SetManualTarget(null);
                        await _notifier.NotifyAsync("Timer target cleared.", Severity.Info);
                    },
                    Keywords: [KwClear, "none", KwEmpty, "remove"]));
            }

            items.Add(new CommandItem(
                Id: "target-config-custom",
                Title: "Custom target label...",
                Subtitle: "Type a custom free-text label for this session",
                Category: "Target",
                Icon: Icons.Material.Filled.Edit,
                Action: PromptSetCustomTargetAsync,
                Keywords: [KwCustom, KwTarget, KwLabel, "text", "manual"]));

            var snapshot = await _boardData.GetSnapshotAsync();

            foreach (var h in snapshot.Habits)
            {
                items.Add(new CommandItem(
                    Id: $"target-config-habit-{h.Id}",
                    Title: h.Title,
                    Subtitle: $"Habit, +{h.Counter}, -{h.NegativeCounter}",
                    Category: "Habits",
                    Icon: Icons.Material.Filled.Repeat,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Habit", h.Title, h.Id);
                        await _notifier.NotifyAsync($"Session target set to habit '{h.Title}'.", Severity.Info);
                    },
                    Keywords: [KwHabit, h.Title]));
            }

            foreach (var d in snapshot.Dailies)
            {
                var isDone = d.IsCompleted;
                var dailySub = isDone ? $"Daily, completed today, streak: {d.Counter}" : $"Daily, streak: {d.Counter}";
                items.Add(new CommandItem(
                    Id: $"target-config-daily-{d.Id}",
                    Title: d.Title,
                    Subtitle: dailySub,
                    Category: "Dailies",
                    Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Daily", d.Title, d.Id);
                        await _notifier.NotifyAsync($"Session target set to daily '{d.Title}'.", Severity.Info);
                    },
                    Keywords: [KwDaily, d.Title]));
            }

            foreach (var t in snapshot.Todos.Where(todo => !todo.IsCompleted))
            {
                var due = t.TodoDueDate.HasValue ? $"Due {t.TodoDueDate.Value:MMM d}" : "Open";
                items.Add(new CommandItem(
                    Id: $"target-config-todo-{t.Id}",
                    Title: t.Title,
                    Subtitle: $"To-do, {due}",
                    Category: "To-dos",
                    Icon: Icons.Material.Filled.CheckBoxOutlineBlank,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Todo", t.Title, t.Id);
                        await _notifier.NotifyAsync($"Session target set to to-do '{t.Title}'.", Severity.Info);
                    },
                    Keywords: [KwTodo, t.Title]));
            }
        }
        catch
        {
            // Best effort.
        }

        return items;
    }

    private Task<List<CommandItem>> GetDurationConfigurationCommandsAsync()
    {
        var targetDisplay = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
        List<CommandItem> list =
        [
            new(
                Id: "duration-config-custom",
                Title: "Custom duration and start...",
                Subtitle: $"Enter custom duration and immediately start session for '{targetDisplay}'",
                Category: DurationCategory,
                Icon: Icons.Material.Filled.EditCalendar,
                Action: () => PromptCustomDurationAndStartAsync(_timer.TargetType, _timer.TargetId, _timer.BoardItemId, targetDisplay),
                Keywords: [KwCustom, KwDuration, KwStart, KwMinutes]),
            new(
                Id: "duration-config-custom-milestone",
                Title: "Set custom duration milestone...",
                Subtitle: "Set time's up alert milestone without starting timer",
                Category: DurationCategory,
                Icon: Icons.Material.Filled.HourglassTop,
                Action: PromptSetCustomDurationAsync,
                Keywords: [KwCustom, KwDuration, "alert", "milestone"]),
            new(
                Id: "duration-config-open",
                Title: "Continuous count-up without alert",
                Subtitle: _timer.FocusAlertAfter is null
                    ? "Currently selected. Stopwatch will run until manually paused or stopped"
                    : "Stopwatch will run until manually paused or stopped",
                Category: DurationCategory,
                Icon: _timer.FocusAlertAfter is null ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.AllInclusive,
                Action: async () =>
                {
                    _close();
                    _timer.FocusAlertAfter = null;
                    await _notifier.NotifyAsync("Focus duration cleared for continuous session.", Severity.Info);
                },
                Keywords: [KwOpen, KwContinuous, KwClear, KwStopwatch]),
            BuildDurationMilestoneCommand(15, "15 minutes", [Kw15, Kw15M, "quarter"]),
            BuildDurationMilestoneCommand(25, "25 minutes", [Kw25, Kw25M]),
            BuildDurationMilestoneCommand(30, "30 minutes", [Kw30, Kw30M, "half hour"]),
            BuildDurationMilestoneCommand(45, "45 minutes", [Kw45, Kw45M]),
            BuildDurationMilestoneCommand(60, "60 minutes, 1 hour", ["60", "60m", "hour", "1h"]),
            BuildDurationMilestoneCommand(90, "90 minutes, 1.5 hours", ["90", "90m", "1.5h"]),
        ];

        if (_timer.PomodoroModeEnabled)
        {
            list.Insert(0, new(
                Id: "duration-pomodoro-info",
                Title: $"Pomodoro interval: {GlobalTimerService.FormatTimeSpan(_timer.WorkDuration)} work and {GlobalTimerService.FormatTimeSpan(_timer.ShortBreakDuration)} break",
                Subtitle: "Configured in Settings. Setting a custom duration above switches to Stopwatch mode.",
                Category: DurationCategory,
                Icon: Icons.Material.Filled.Settings,
                Action: () => _navigate("/settings"),
                Keywords: [KwPomodoro, "settings", KwInterval, KwDuration]));
        }

        return Task.FromResult(list);
    }

    private CommandItem BuildDurationMilestoneCommand(int minutes, string title, string[] keywords)
    {
        var duration = TimeSpan.FromMinutes(minutes);
        var isCurrent = _timer.FocusAlertAfter == duration;
        return new(
            Id: $"duration-config-{minutes}m",
            Title: title,
            Subtitle: isCurrent
                ? $"Currently selected. Set time's up alert milestone to {minutes} minutes"
                : $"Set time's up alert milestone to {minutes} minutes",
            Category: DurationCategory,
            Icon: isCurrent ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timer,
            Action: () => SetDurationMilestoneAsync(duration, minutes),
            Keywords: keywords);
    }

    private async Task SetDurationMilestoneAsync(TimeSpan duration, int minutes)
    {
        _close();
        _timer.FocusAlertAfter = duration;
        await _notifier.NotifyAsync($"Focus duration set to {minutes} minutes.", Severity.Info);
    }
}
