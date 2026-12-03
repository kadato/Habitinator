using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>The action-category timer commands and the session lifecycle methods.</summary>
internal sealed partial class TimerPaletteCommands
{
    public void AddTimerActionCommands(List<CommandItem> list)
    {
        if (_timer.IsRunning || _timer.Elapsed > TimeSpan.Zero || (_timer.PomodoroModeEnabled && _timer.CurrentPomodoroState != PomodoroState.Idle))
        {
            list.Add(CreateSetupCommand(ActionsCategory));
        }

        var targetDisplay = string.IsNullOrWhiteSpace(_timer.TargetId) ? Loc.Board["None"] : _timer.TargetId;
        list.Add(new(
            Id: "timer-set-target",
            Title: Loc.Board["Set session target…"],
            Subtitle: Loc.Board["Target: {0} - Assign habit, daily, to-do, or custom label", targetDisplay],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.AdsClick,
            ChildrenProvider: GetTimerTargetConfigurationCommandsAsync,
            Keywords: [KwTimer, KwTarget, KwFocus, "item", KwHabit, KwDaily, KwTodo, "custom target", KwLabel, "set target"]));

        string durationSubtitle;
        if (_timer.PomodoroModeEnabled)
        {
            durationSubtitle = Loc.Board["Pomodoro mode active with {0} interval. Select to configure.", GlobalTimerService.FormatTimeSpan(_timer.WorkDuration)];
        }
        else if (_timer.FocusAlertAfter.HasValue)
        {
            durationSubtitle = Loc.Board["Current alert: {0}", GlobalTimerService.FormatTimeSpan(_timer.FocusAlertAfter.Value)];
        }
        else
        {
            durationSubtitle = Loc.Board["Continuous count-up without alert"];
        }

        list.Add(new(
            Id: "timer-set-duration",
            Title: Loc.Board["Set focus duration…"],
            Subtitle: durationSubtitle,
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.HourglassTop,
            ChildrenProvider: GetDurationConfigurationCommandsAsync,
            Keywords: [KwTimer, KwDuration, "alert", "time's up", KwFocus, KwMinutes, "length", "custom duration"]));

        // Reset lives in the suggested catalog whenever a session exists, so it is not repeated here.

        if (_timer.TargetId is not null)
        {
            list.Add(new(
                Id: "timer-clear-target",
                Title: Loc.Board["Clear timer target"],
                Subtitle: Loc.Board["Active target: {0}", _timer.TargetId],
                Category: ActionsCategory,
                Icon: Icons.Material.Filled.TimerOff,
                Action: async () =>
                {
                    _close();
                    _timer.SetManualTarget(null);
                    await _notifier.NotifyAsync(Loc.Board["Timer target cleared."], Severity.Info);
                },
                Keywords: [KwTimer, "clear target", KwTarget, KwStop]));
        }

        list.Add(new(
            Id: "timer-toggle-pomodoro",
            Title: _timer.PomodoroModeEnabled ? Loc.Board["Disable Pomodoro mode"] : Loc.Board["Enable Pomodoro mode"],
            Subtitle: _timer.PomodoroModeEnabled ? Loc.Board["Switch to open Stopwatch focus mode"] : Loc.Board["Switch to interval focus sessions with scheduled breaks"],
            Category: ActionsCategory,
            Icon: Icons.Material.Filled.Timelapse,
            Action: TogglePomodoroModeAsync,
            Keywords: [KwPomodoro, KwModraw, KwTimer, KwInterval, KwBreak, KwVirtualSession, "mode"]));
    }

    public async Task TogglePomodoroModeAsync()
    {
        _close();
        _timer.TogglePomodoroMode();
        await _notifier.NotifyAsync(
            _timer.PomodoroModeEnabled ? Loc.Board["Pomodoro mode enabled."] : Loc.Board["Pomodoro mode disabled. Stopwatch mode enabled."],
            Severity.Info);
    }

    public async Task StopTimerSessionAsync()
    {
        _close();
        var elapsed = _timer.Stop();
        _timer.ClearTargetAndFocus();
        if (elapsed > TimeSpan.Zero)
        {
            if (_timerSessionLog is not null)
            {
                var result = await _timerSessionLog.LogStoppedSessionAsync(elapsed);
                if (result.BoardUpdateFailed || !result.BoardProgressed)
                {
                    await _notifier.NotifyAsync(result.UserMessage, result.BoardUpdateFailed ? Severity.Error : Severity.Success);
                }
            }
            else
            {
                await _notifier.NotifyAsync(Loc.Board["Focus session stopped. Logged {0}.", GlobalTimerService.FormatTimeSpan(elapsed)], Severity.Success);
            }
            await _notifyRefresh();
        }
        else
        {
            await _notifier.NotifyAsync(Loc.Board["Focus session stopped."], Severity.Info);
        }
    }

    public async Task StartPomodoroSessionAsync()
    {
        _close();
        _timer.PomodoroModeEnabled = true;
        if (!_timer.IsRunning)
        {
            _timer.Start();
        }
        var targetName = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
        await _notifier.NotifyAsync(Loc.Board["Pomodoro session started for '{0}'.", targetName], Severity.Info);
    }
}
