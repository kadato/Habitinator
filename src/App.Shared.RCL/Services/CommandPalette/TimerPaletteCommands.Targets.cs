using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>The session target and focus duration configuration submenus.</summary>
internal sealed partial class TimerPaletteCommands
{
    private async Task<List<CommandItem>> GetTimerTargetConfigurationCommandsAsync()
    {
        var items = new List<CommandItem>();
        if (_timer.TargetId is not null)
        {
            items.Add(new CommandItem(
                Id: "target-config-clear",
                Title: Loc.Board["Clear active target"],
                Subtitle: Loc.Board["Remove current target '{0}'", _timer.TargetId],
                Category: CommandPaletteCategories.Target,
                Icon: Icons.Material.Filled.TimerOff,
                Action: async () =>
                {
                    _close();
                    _timer.SetManualTarget(null);
                    await _notifier.NotifyAsync(Loc.Board["Timer target cleared."], Severity.Info);
                },
                Keywords: [KwClear, "none", KwEmpty, "remove"]));
        }

        items.Add(new CommandItem(
            Id: "target-config-custom",
            Title: Loc.Board["Custom target label…"],
            Subtitle: Loc.Board["Type a custom free-text label for this session"],
            Category: CommandPaletteCategories.Target,
            Icon: Icons.Material.Filled.Edit,
            Action: PromptSetCustomTargetAsync,
            Keywords: [KwCustom, KwTarget, KwLabel, "text", "manual"]));

        App.Shared.RCL.Models.BoardSnapshot? snapshot = null;
        try
        {
            snapshot = await _boardData.GetSnapshotAsync();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            await _notifier.NotifyAsync(Loc.Board["Couldn't load board. Try again."], Severity.Warning);
        }

        if (snapshot is not null)
        {
            foreach (var h in snapshot.Habits)
            {
                items.Add(new CommandItem(
                    Id: $"target-config-habit-{h.Id}",
                    Title: h.Title,
                    Subtitle: Loc.Board["Habit, +{0}, -{1}", h.Counter, h.NegativeCounter],
                    Category: CommandPaletteCategories.Habits,
                    Icon: Icons.Material.Filled.Repeat,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Habit", h.Title, h.Id);
                        await _notifier.NotifyAsync(Loc.Board["Session target set to habit '{0}'.", h.Title], Severity.Info);
                    },
                    Keywords: [KwHabit, h.Title]));
            }

            foreach (var d in snapshot.Dailies)
            {
                var isDone = d.IsCompleted;
                var dailySub = isDone ? Loc.Board["Daily, completed today, streak: {0}", d.Counter] : Loc.Board["Daily, streak: {0}", d.Counter];
                items.Add(new CommandItem(
                    Id: $"target-config-daily-{d.Id}",
                    Title: d.Title,
                    Subtitle: dailySub,
                    Category: CommandPaletteCategories.Dailies,
                    Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Daily", d.Title, d.Id);
                        await _notifier.NotifyAsync(Loc.Board["Session target set to daily '{0}'.", d.Title], Severity.Info);
                    },
                    Keywords: [KwDaily, d.Title]));
            }

            foreach (var t in snapshot.Todos.Where(todo => !todo.IsCompleted))
            {
                var due = t.TodoDueDate.HasValue ? Loc.Board["Due {0}", t.TodoDueDate.Value.ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture)] : Loc.Board["Open"];
                items.Add(new CommandItem(
                    Id: $"target-config-todo-{t.Id}",
                    Title: t.Title,
                    Subtitle: Loc.Board["To-do, {0}", due],
                    Category: CommandPaletteCategories.Todos,
                    Icon: Icons.Material.Filled.CheckBoxOutlineBlank,
                    Action: async () =>
                    {
                        _close();
                        _timer.SelectTarget("Todo", t.Title, t.Id);
                        await _notifier.NotifyAsync(Loc.Board["Session target set to to-do '{0}'.", t.Title], Severity.Info);
                    },
                    Keywords: [KwTodo, t.Title]));
            }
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
                Title: Loc.Board["Custom duration and start…"],
                Subtitle: Loc.Board["Enter custom duration and immediately start session for '{0}'", targetDisplay],
                Category: DurationCategory,
                Icon: Icons.Material.Filled.EditCalendar,
                Action: () => PromptCustomDurationAndStartAsync(_timer.TargetType, _timer.TargetId, _timer.BoardItemId, targetDisplay),
                Keywords: [KwCustom, KwDuration, KwStart, KwMinutes]),
            new(
                Id: "duration-config-custom-milestone",
                Title: Loc.Board["Set custom duration milestone…"],
                Subtitle: Loc.Board["Set time's up alert milestone without starting timer"],
                Category: DurationCategory,
                Icon: Icons.Material.Filled.HourglassTop,
                Action: PromptSetCustomDurationAsync,
                Keywords: [KwCustom, KwDuration, "alert", "milestone"]),
            new(
                Id: "duration-config-open",
                Title: Loc.Board["Continuous count-up without alert"],
                Subtitle: _timer.FocusAlertAfter is null
                    ? Loc.Board["Currently selected. Stopwatch will run until manually paused or stopped"]
                    : Loc.Board["Stopwatch will run until manually paused or stopped"],
                Category: DurationCategory,
                Icon: _timer.FocusAlertAfter is null ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.AllInclusive,
                Action: async () =>
                {
                    _close();
                    _timer.FocusAlertAfter = null;
                    await _notifier.NotifyAsync(Loc.Board["Focus duration cleared for continuous session."], Severity.Info);
                },
                Keywords: [KwOpen, KwContinuous, KwClear, KwStopwatch]),
            BuildDurationMilestoneCommand(15, Loc.Board["15 minutes"], [Kw15, Kw15M, "quarter"]),
            BuildDurationMilestoneCommand(25, Loc.Board["25 minutes"], [Kw25, Kw25M]),
            BuildDurationMilestoneCommand(30, Loc.Board["30 minutes"], [Kw30, Kw30M, "half hour"]),
            BuildDurationMilestoneCommand(45, Loc.Board["45 minutes"], [Kw45, Kw45M]),
            BuildDurationMilestoneCommand(60, Loc.Board["60 minutes, 1 hour"], ["60", "60m", "hour", "1h"]),
            BuildDurationMilestoneCommand(90, Loc.Board["90 minutes, 1.5 hours"], ["90", "90m", "1.5h"]),
        ];

        if (_timer.PomodoroModeEnabled)
        {
            list.Insert(0, new(
                Id: "duration-pomodoro-info",
                Title: Loc.Board["Pomodoro interval: {0} work and {1} break", GlobalTimerService.FormatTimeSpan(_timer.WorkDuration), GlobalTimerService.FormatTimeSpan(_timer.ShortBreakDuration)],
                Subtitle: Loc.Board["Configured in Settings. Setting a custom duration above switches to Stopwatch mode."],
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
                ? Loc.Board["Currently selected. Set time's up alert milestone to {0} minutes", minutes]
                : Loc.Board["Set time's up alert milestone to {0} minutes", minutes],
            Category: DurationCategory,
            Icon: isCurrent ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timer,
            Action: () => SetDurationMilestoneAsync(duration, minutes),
            Keywords: keywords);
    }

    private async Task SetDurationMilestoneAsync(TimeSpan duration, int minutes)
    {
        _close();
        _timer.FocusAlertAfter = duration;
        await _notifier.NotifyAsync(Loc.Board["Focus duration set to {0} minutes.", minutes], Severity.Info);
    }
}
