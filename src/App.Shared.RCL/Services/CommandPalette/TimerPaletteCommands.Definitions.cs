using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>
///     One definition per timer command, shared by the suggested, action, and search catalogs.
/// </summary>
/// <remarks>
///     Each catalog keeps its own category and id so the palette still groups commands by state
///     and tracks recents separately. Titles, subtitles, icons, keywords, and actions come from
///     here so the three copies cannot drift.
/// </remarks>
internal sealed partial class TimerPaletteCommands
{
    private CommandItem CreateSetupCommand(string category, string id = "timer-setup-and-start")
    {
        var sessionActive = _timer.IsRunning ||
                            _timer.Elapsed > TimeSpan.Zero ||
                            (_timer.PomodoroModeEnabled && _timer.CurrentPomodoroState != PomodoroState.Idle);

        return new CommandItem(
            Id: id,
            Title: sessionActive ? Loc.Board["Start new focus session…"] : Loc.Board["Start focus session…"],
            Subtitle: Loc.Board["Choose Stopwatch or Pomodoro mode, then select target and duration"],
            Category: category,
            Icon: Icons.Material.Filled.PlayCircleOutline,
            ChildrenProvider: GetTimerModeSelectionCommandsAsync,
            Keywords:
            [
                KwTimer, KwSession, KwVirtualSession, KwStart, KwTarget, KwFocus, KwDuration, "explore",
                KwEmpty, KwModraw, KwPomodoro, KwComodoro, KwStopwatch, KwHabit, KwDaily, KwTodo
            ]);
    }

    private CommandItem CreatePauseCommand(string category, string id = "timer-pause") =>
        new(
            Id: id,
            Title: Loc.Board["Pause focus timer"],
            Subtitle: _timer.PomodoroModeEnabled
                ? Loc.Board["Pause active {0}", _timer.StatusLabel]
                : Loc.Board["Temporarily pause the running session"],
            Category: category,
            Icon: Icons.Material.Filled.Pause,
            Action: () =>
            {
                _close();
                _timer.Pause();
                return Task.CompletedTask;
            },
            Keywords: [KwTimer, "pause", KwSession, KwVirtualSession, KwFocus, KwBreak]);

    private CommandItem CreateResumeCommand(string category, string id = "timer-resume") =>
        new(
            Id: id,
            Title: Loc.Board["Resume focus session"],
            Subtitle: _timer.PomodoroModeEnabled
                ? Loc.Board["Resume Pomodoro, {0} remaining", _timer.GetDisplayTime()]
                : Loc.Board["Resume focus session, {0} elapsed", GlobalTimerService.FormatTimeSpan(_timer.Elapsed)],
            Category: category,
            Icon: Icons.Material.Filled.PlayArrow,
            ShortcutBadge: ShortcutS,
            Action: () =>
            {
                _close();
                _timer.Start();
                return Task.CompletedTask;
            },
            Keywords: [KwTimer, "resume", KwStart, KwFocus, KwSession, KwVirtualSession]);

    private CommandItem CreateStopCommand(
        string category,
        string id = TimerStopId,
        string? subtitle = null) =>
        new(
            Id: id,
            Title: Loc.Board["Stop and log focus session"],
            Subtitle: subtitle ??
                      (IsOnBreak()
                          ? Loc.Board["Reset and end the active Pomodoro cycle"]
                          : Loc.Board["Stop and log session of {0}", GlobalTimerService.FormatTimeSpan(_timer.Elapsed)]),
            Category: category,
            Icon: Icons.Material.Filled.Stop,
            Action: StopTimerSessionAsync,
            Keywords: [KwTimer, KwStop, KwSession, KwVirtualSession, KwFocus, KwLog, KwLock, KwEnd]);

    private CommandItem CreateResetCommand(string category, string id = TimerResetId) =>
        new(
            Id: id,
            Title: ResetFocusTimerTitle,
            Subtitle: _timer.PomodoroModeEnabled ? ResetPomodoroIdleSubtitle : ResetSessionZeroSubtitle,
            Category: category,
            Icon: Icons.Material.Filled.Refresh,
            Action: async () =>
            {
                _close();
                var pomodoro = _timer.PomodoroModeEnabled;
                _timer.ResetSession();
                await _notifier.NotifyAsync(
                    pomodoro ? PomodoroResetIdleMessage : StopwatchResetZeroMessage,
                    Severity.Info);
            },
            Keywords: [KwTimer, KwReset, KwClear, KwZero]);
}
