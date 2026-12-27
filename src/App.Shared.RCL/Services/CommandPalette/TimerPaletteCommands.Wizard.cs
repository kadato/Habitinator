using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>The multi-step start wizard: mode, target, duration, and custom dialogs.</summary>
internal sealed partial class TimerPaletteCommands
{
    private async Task PromptCustomDurationAndStartAsync(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        _close();
        var parameters = new DialogParameters<SetFocusDurationDialog>
        {
            { x => x.TargetTitle, displayLabel },
            { x => x.InitialDuration, _timer.FocusAlertAfter },
            { x => x.StartSession, true }
        };
        var dialog = await _dialogs.ShowAsync<SetFocusDurationDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled)
        {
            var duration = result.Data as TimeSpan?;
            ApplyTarget(targetType, targetTitle, boardItemId, displayLabel);
            _timer.PomodoroModeEnabled = false;
            _timer.FocusAlertAfter = duration;
            _timer.Start();
            var durLabel = duration.HasValue ? GlobalTimerService.FormatTimeSpan(duration.Value) : KwContinuous;
            await _notifier.NotifyAsync(Loc.Board["Started {0} focus session for '{1}'.", durLabel, displayLabel], Severity.Info);
        }
    }

    private async Task PromptCustomPomodoroDurationAndStartAsync(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        _close();
        var parameters = new DialogParameters<SetFocusDurationDialog>
        {
            { x => x.TargetTitle, Loc.Board["{0}, Pomodoro", displayLabel] },
            { x => x.InitialDuration, _timer.WorkDuration },
            { x => x.StartSession, true }
        };
        var dialog = await _dialogs.ShowAsync<SetFocusDurationDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled)
        {
            var duration = result.Data as TimeSpan?;
            _timer.PomodoroModeEnabled = true;
            if (duration.HasValue && duration.Value > TimeSpan.Zero)
            {
                _timer.WorkDuration = duration.Value;
                _timer.FocusAlertAfter = duration.Value;
            }
            ApplyTarget(targetType, targetTitle, boardItemId, displayLabel);
            _timer.Start();
            var durLabel = duration.HasValue ? GlobalTimerService.FormatTimeSpan(duration.Value) : GlobalTimerService.FormatTimeSpan(_timer.WorkDuration);
            await _notifier.NotifyAsync(Loc.Board["Pomodoro session of {0} work started for '{1}'.", durLabel, displayLabel], Severity.Info);
        }
    }

    private async Task PromptCustomTargetAndDurationFlowAsync(bool isPomodoro)
    {
        _close();
        var parameters = new DialogParameters<SetSessionTargetDialog>
        {
            { x => x.CurrentTarget, _timer.TargetId }
        };
        var dialog = await _dialogs.ShowAsync<SetSessionTargetDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled && result.Data is string customTarget && !string.IsNullOrWhiteSpace(customTarget))
        {
            var trimmed = customTarget.Trim();
            if (isPomodoro)
            {
                await PromptCustomPomodoroDurationAndStartAsync(null, null, null, trimmed);
            }
            else
            {
                await PromptCustomDurationAndStartAsync(null, null, null, trimmed);
            }
        }
    }

    private async Task PromptSetCustomTargetAsync()
    {
        _close();
        var parameters = new DialogParameters<SetSessionTargetDialog>
        {
            { x => x.CurrentTarget, _timer.TargetId }
        };
        var dialog = await _dialogs.ShowAsync<SetSessionTargetDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled && result.Data is string customTarget)
        {
            var trimmed = customTarget.Trim();
            _timer.SetManualTarget(string.IsNullOrWhiteSpace(trimmed) ? null : trimmed);
            var label = string.IsNullOrWhiteSpace(trimmed) ? Loc.Board["Cleared session target."] : Loc.Board["Session target set to '{0}'.", trimmed];
            await _notifier.NotifyAsync(label, Severity.Info);
        }
    }

    private async Task PromptSetCustomDurationAsync()
    {
        _close();
        var parameters = new DialogParameters<SetFocusDurationDialog>
        {
            { x => x.TargetTitle, _timer.TargetId },
            { x => x.InitialDuration, _timer.FocusAlertAfter },
            { x => x.StartSession, false }
        };
        var dialog = await _dialogs.ShowAsync<SetFocusDurationDialog>(string.Empty, parameters, DialogDefaults.SmallEditor);
        var result = await dialog.Result;
        if (result is not null && !result.Canceled)
        {
            var duration = result.Data as TimeSpan?;
            _timer.PomodoroModeEnabled = false;
            _timer.FocusAlertAfter = duration;
            var label = duration.HasValue ? GlobalTimerService.FormatTimeSpan(duration.Value) : KwContinuous;
            await _notifier.NotifyAsync(Loc.Board["Focus duration milestone set to {0}.", label], Severity.Info);
        }
    }

    private Task<List<CommandItem>> GetTimerModeSelectionCommandsAsync()
    {
        return Task.FromResult<List<CommandItem>>([
            new(
                Id: "mode-stopwatch",
                Title: !_timer.PomodoroModeEnabled ? Loc.Board["Stopwatch session, active mode"] : Loc.Board["Stopwatch session"],
                Subtitle: !_timer.PomodoroModeEnabled
                    ? Loc.Board["Currently active mode. Open count-up focus with optional duration milestone"]
                    : Loc.Board["Open count-up focus with optional duration milestone"],
                Category: ModeCategory,
                Icon: !_timer.PomodoroModeEnabled ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timer,
                ChildrenProvider: () => GetTargetsForModeAsync(isPomodoro: false),
                Keywords: [KwStopwatch, KwTimer, KwOpen, KwContinuous, "count-up"]),

            new(
                Id: "mode-pomodoro",
                Title: _timer.PomodoroModeEnabled ? Loc.Board["Pomodoro session, active mode"] : Loc.Board["Pomodoro session"],
                Subtitle: _timer.PomodoroModeEnabled
                    ? Loc.Board["Currently active mode. Interval focus with scheduled work and break periods"]
                    : Loc.Board["Interval focus with scheduled work and break periods"],
                Category: ModeCategory,
                Icon: _timer.PomodoroModeEnabled ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timelapse,
                ChildrenProvider: () => GetTargetsForModeAsync(isPomodoro: true),
                Keywords: [KwPomodoro, KwComodoro, KwModraw, KwInterval, KwWork, KwBreak])
        ]);
    }

    private async Task<List<CommandItem>> GetTargetsForModeAsync(bool isPomodoro)
    {
        var modeName = isPomodoro ? Loc.Board["Pomodoro"] : Loc.Board["Stopwatch"];
        var targets = new List<CommandItem>
        {
            new(
                Id: "timer-target-empty",
                Title: Loc.Board["Untargeted session"],
                Subtitle: Loc.Board["Start {0} session without an item target", modeName],
                Category: CommandPaletteCategories.SessionTarget,
                Icon: Icons.Material.Outlined.HourglassEmpty,
                ChildrenProvider: () => Task.FromResult(GetDurationsForTargetAndMode(isPomodoro, null, null, null, GeneralSessionLabel)),
                Keywords: [KwEmpty, "none", "general", KwOpen, "free", KwSession]),

            new(
                Id: "timer-target-custom",
                Title: Loc.Board["Custom target label…"],
                Subtitle: Loc.Board["Type a custom session label and choose duration for {0}", modeName],
                Category: CommandPaletteCategories.SessionTarget,
                Icon: Icons.Material.Filled.Edit,
                Action: () => PromptCustomTargetAndDurationFlowAsync(isPomodoro),
                Keywords: [KwCustom, KwTarget, KwLabel, "text", "manual"])
        };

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
                targets.Add(new CommandItem(
                    Id: $"timer-target-habit-{h.Id}",
                    Title: h.Title,
                    Subtitle: Loc.Board["Habit, +{0}, -{1}", h.Counter, h.NegativeCounter],
                    Category: CommandPaletteCategories.Habits,
                    Icon: Icons.Material.Filled.Repeat,
                    ChildrenProvider: () => Task.FromResult(GetDurationsForTargetAndMode(isPomodoro, "Habit", h.Title, h.Id, h.Title)),
                    Keywords: [KwHabit, h.Title]));
            }

            foreach (var d in snapshot.Dailies)
            {
                var isDone = d.IsCompleted;
                var dailySub = isDone ? Loc.Board["Daily, completed today, streak: {0}", d.Counter] : Loc.Board["Daily, streak: {0}", d.Counter];
                targets.Add(new CommandItem(
                    Id: $"timer-target-daily-{d.Id}",
                    Title: d.Title,
                    Subtitle: dailySub,
                    Category: CommandPaletteCategories.Dailies,
                    Icon: isDone ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.CalendarToday,
                    ChildrenProvider: () => Task.FromResult(GetDurationsForTargetAndMode(isPomodoro, "Daily", d.Title, d.Id, d.Title)),
                    Keywords: [KwDaily, d.Title]));
            }

            foreach (var t in snapshot.Todos.Where(todo => !todo.IsCompleted))
            {
                var due = t.TodoDueDate.HasValue ? Loc.Board["Due {0}", t.TodoDueDate.Value.ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture)] : Loc.Board["Open"];
                targets.Add(new CommandItem(
                    Id: $"timer-target-todo-{t.Id}",
                    Title: t.Title,
                    Subtitle: Loc.Board["To-do, {0}", due],
                    Category: CommandPaletteCategories.Todos,
                    Icon: Icons.Material.Filled.CheckBoxOutlineBlank,
                    ChildrenProvider: () => Task.FromResult(GetDurationsForTargetAndMode(isPomodoro, "Todo", t.Title, t.Id, t.Title)),
                    Keywords: [KwTodo, t.Title]));
            }
        }

        return targets;
    }

    private List<CommandItem> GetDurationsForTargetAndMode(bool isPomodoro, string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        var targetSlug = targetTitle is not null ? targetTitle.Replace(" ", "-", StringComparison.Ordinal).ToLowerInvariant() : "empty";
        return isPomodoro
            ? GetPomodoroDurations(targetSlug, targetType, targetTitle, boardItemId, displayLabel)
            : GetStopwatchDurations(targetSlug, targetType, targetTitle, boardItemId, displayLabel);
    }

    private List<CommandItem> GetPomodoroDurations(string targetSlug, string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel) =>
    [
        new(
            Id: $"start-{targetSlug}-custom",
            Title: Loc.Board["Custom work duration and start…"],
            Subtitle: Loc.Board["Enter custom minutes like 35m and start immediately"],
            Category: DurationCategory,
            Icon: Icons.Material.Filled.EditCalendar,
            Action: () => PromptCustomPomodoroDurationAndStartAsync(targetType, targetTitle, boardItemId, displayLabel),
            Keywords: [KwCustom, KwDuration, KwPomodoro, KwMinutes]),
        new(
            Id: $"start-{targetSlug}-pomodoro",
            Title: Loc.Board["Default interval, {0}m work", _timer.WorkDuration.TotalMinutes.ToString("0", System.Globalization.CultureInfo.CurrentCulture)],
            Subtitle: Loc.Board["Currently configured. Start standard {0} work session", GlobalTimerService.FormatTimeSpan(_timer.WorkDuration)],
            Category: DurationCategory,
            Icon: Icons.Material.Filled.CheckCircle,
            Action: () => StartPomodoroWithWorkDurationAsync(targetType, targetTitle, boardItemId, displayLabel, _timer.WorkDuration),
            Keywords: [KwPomodoro, "default", "standard"]),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 15),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 20),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 25),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 30),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 45),
        BuildPomodoroIntervalCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 50),
    ];

    private CommandItem BuildPomodoroIntervalCommand(string targetSlug, string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel, int minutes)
    {
        var workDuration = TimeSpan.FromMinutes(minutes);
        var isCurrent = _timer.WorkDuration == workDuration;
        return new(
            Id: $"start-{targetSlug}-pomo-{minutes}m",
            Title: Loc.Board["{0}-minute work interval", minutes],
            Subtitle: isCurrent
                ? Loc.Board["Currently configured. Start {0}-minute Pomodoro work session", minutes]
                : Loc.Board["Start {0}-minute Pomodoro work session", minutes],
            Category: DurationCategory,
            Icon: isCurrent ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timer,
            Action: () => StartPomodoroWithWorkDurationAsync(targetType, targetTitle, boardItemId, displayLabel, workDuration),
            Keywords: [$"{minutes}", $"{minutes}m"]);
    }

    private List<CommandItem> GetStopwatchDurations(string targetSlug, string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        List<CommandItem> list =
        [
            new(
                Id: $"start-{targetSlug}-custom",
                Title: Loc.Board["Custom duration and start…"],
                Subtitle: Loc.Board["Enter custom minutes or mm:ss and start immediately"],
                Category: DurationCategory,
                Icon: Icons.Material.Filled.EditCalendar,
                Action: () => PromptCustomDurationAndStartAsync(targetType, targetTitle, boardItemId, displayLabel),
                Keywords: [KwCustom, KwDuration, "time", KwMinutes]),
            new(
                Id: $"start-{targetSlug}-open",
                Title: Loc.Board["Continuous count-up without limit"],
                Subtitle: _timer.FocusAlertAfter is null
                    ? Loc.Board["Currently selected. Run stopwatch with no time alert"]
                    : Loc.Board["Run stopwatch with no time alert"],
                Category: DurationCategory,
                Icon: _timer.FocusAlertAfter is null
                    ? Icons.Material.Filled.CheckCircle
                    : Icons.Material.Filled.AllInclusive,
                Action: () => StartOpenStopwatchAsync(targetType, targetTitle, boardItemId, displayLabel),
                Keywords: [KwOpen, KwContinuous, KwStopwatch, "unlimited"]),
            BuildStopwatchDurationCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 15, [Kw15, Kw15M, "15 min", "quarter"]),
            BuildStopwatchDurationCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 25, [Kw25, Kw25M, "25 min"]),
            BuildStopwatchDurationCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 30, [Kw30, Kw30M, "30 min", "half hour"]),
            BuildStopwatchDurationCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 45, [Kw45, Kw45M, "45 min"]),
            BuildStopwatchDurationCommand(targetSlug, targetType, targetTitle, boardItemId, displayLabel, 60, ["60", "60m", "60 min", "hour", "1h"]),
        ];
        return list;
    }

    private CommandItem BuildStopwatchDurationCommand(string targetSlug, string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel, int minutes, string[] keywords)
    {
        var duration = TimeSpan.FromMinutes(minutes);
        var isCurrent = _timer.FocusAlertAfter == duration;
        var title = minutes == 60 ? Loc.Board["60 minutes, 1 hour"] : Loc.Board["{0} minutes", minutes];
        return new(
            Id: $"start-{targetSlug}-{minutes}m",
            Title: title,
            Subtitle: isCurrent
                ? Loc.Board["Currently selected. Start stopwatch with alert after {0} minutes", minutes]
                : Loc.Board["Start stopwatch with alert after {0} minutes", minutes],
            Category: DurationCategory,
            Icon: isCurrent ? Icons.Material.Filled.CheckCircle : Icons.Material.Filled.Timer,
            Action: () => StartStopwatchWithDurationAsync(targetType, targetTitle, boardItemId, displayLabel, duration),
            Keywords: keywords);
    }

    private async Task StartOpenStopwatchAsync(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        _close();
        _timer.PomodoroModeEnabled = false;
        _timer.FocusAlertAfter = null;
        ApplyTarget(targetType, targetTitle, boardItemId, displayLabel);
        _timer.Start();
        await _notifier.NotifyAsync(Loc.Board["Started open stopwatch session for '{0}'.", displayLabel], Severity.Info);
    }

    private void ApplyTarget(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel)
    {
        // Starting a new session from the wizard replaces any active or paused one.
        _timer.ResetSession();
        if (targetType is not null && targetTitle is not null)
        {
            _timer.SelectTarget(targetType, targetTitle, boardItemId);
        }
        else if (displayLabel != GeneralSessionLabel)
        {
            _timer.SetManualTarget(displayLabel);
        }
        else
        {
            _timer.SetManualTarget(null);
        }
    }

    private async Task StartPomodoroWithWorkDurationAsync(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel, TimeSpan workDuration)
    {
        _close();
        _timer.PomodoroModeEnabled = true;
        _timer.WorkDuration = workDuration;
        _timer.FocusAlertAfter = workDuration;
        ApplyTarget(targetType, targetTitle, boardItemId, displayLabel);
        _timer.Start();
        await _notifier.NotifyAsync(Loc.Board["Pomodoro work session of {0} started for '{1}'.", GlobalTimerService.FormatTimeSpan(workDuration), displayLabel], Severity.Info);
    }

    private async Task StartStopwatchWithDurationAsync(string? targetType, string? targetTitle, Guid? boardItemId, string displayLabel, TimeSpan duration)
    {
        _close();
        _timer.PomodoroModeEnabled = false;
        _timer.FocusAlertAfter = duration;
        ApplyTarget(targetType, targetTitle, boardItemId, displayLabel);
        _timer.Start();
        await _notifier.NotifyAsync(Loc.Board["Started {0} focus session for '{1}'.", GlobalTimerService.FormatTimeSpan(duration), displayLabel], Severity.Info);
    }
}
