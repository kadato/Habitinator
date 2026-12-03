using App.Shared.RCL.Components;
using App.Shared.RCL.Components.Dialogs;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Focus timer catalog, search shortcuts, sessions, and the start wizard.</summary>
/// <remarks>
///     The class is split by concern: catalog and suggested commands in this file, action
///     commands and session lifecycle in <c>TimerPaletteCommands.Actions.cs</c>, search
///     shortcuts in <c>TimerPaletteCommands.Shortcuts.cs</c>, the start wizard in
///     <c>TimerPaletteCommands.Wizard.cs</c>, and target and duration configuration in
///     <c>TimerPaletteCommands.Targets.cs</c>.
/// </remarks>
#pragma warning disable S107 // Palette fragment needs timer, board, dialogs, notifier, log, and navigation callbacks together.
internal sealed partial class TimerPaletteCommands(
    GlobalTimerService timer,
    IBoardReadService boardData,
    IDialogService dialogs,
    IUserNotifier notifier,
    ITimerSessionLogService? timerSessionLog,
    Func<string, Task> navigate,
    Action close,
    Func<Task> notifyRefresh)
{
    private readonly GlobalTimerService _timer = timer;
    private readonly IBoardReadService _boardData = boardData;
    private readonly IDialogService _dialogs = dialogs;
    private readonly IUserNotifier _notifier = notifier;
    private readonly ITimerSessionLogService? _timerSessionLog = timerSessionLog;
    private readonly Func<string, Task> _navigate = navigate;
    private readonly Action _close = close;
    private readonly Func<Task> _notifyRefresh = notifyRefresh;

    private const string SuggestedCategory = "Suggested";
    private const string ActionsCategory = "Actions";
    private const string TimerCategory = "Timer";
    private const string DurationCategory = "Duration";
    private const string ModeCategory = "Mode";
    private static string GeneralSessionLabel => Loc.Board["General Session"];
    private static string ResetFocusTimerTitle => Loc.Board["Reset focus timer"];
    private static string ResetPomodoroIdleSubtitle => Loc.Board["Reset Pomodoro intervals and return to idle"];
    private static string ResetSessionZeroSubtitle => Loc.Board["Reset session timer to zero"];
    private static string PomodoroResetIdleMessage => Loc.Board["Pomodoro session reset to idle."];
    private static string StopwatchResetZeroMessage => Loc.Board["Stopwatch timer reset to zero."];
    private const string KwTimer = "timer";
    private const string KwSession = "session";
    private const string KwVirtualSession = "virtual session";
    private const string KwFocus = "focus";
    private const string KwBreak = "break";
    private const string KwReset = "reset";
    private const string KwClear = "clear";
    private const string KwStart = "start";
    private const string KwTarget = "target";
    private const string KwDuration = "duration";
    private const string KwEmpty = "empty";
    private const string KwModraw = "modraw";
    private const string KwComodoro = "comodoro";
    private const string KwPomodoro = "pomodoro";
    private const string KwStopwatch = "stopwatch";
    private const string KwCustom = "custom";
    private const string KwContinuous = "continuous";
    private const string KwOpen = "open";
    private const string KwHabit = "habit";
    private const string KwDaily = "daily";
    private const string KwMinutes = "minutes";
    private const string KwTodo = "todo";
    private const string ShortcutS = "S";
    private const string TimerResetId = "timer-reset";
    private const string TimerStopId = "timer-stop";
    private const string KwStop = "stop";
    private const string KwLog = "log";
    private const string KwLock = "lock";
    private const string KwEnd = "end";
    private const string KwZero = "zero";
    private const string KwWork = "work";
    private const string KwLabel = "label";
    private const string KwInterval = "interval";
    private const string Kw15 = "15";
    private const string Kw15M = "15m";
    private const string Kw25 = "25";
    private const string Kw25M = "25m";
    private const string Kw30 = "30";
    private const string Kw30M = "30m";
    private const string Kw45 = "45";
    private const string Kw45M = "45m";

    public void AddSuggestedTimerCommands(List<CommandItem> list)
    {
        if (_timer.IsRunning)
        {
            AddRunningTimerCommands(list);
            return;
        }

        if (IsOnBreak())
        {
            AddPausedBreakCommands(list);
            return;
        }

        if (HasResumableSession())
        {
            AddPausedResumeCommands(list);
            return;
        }

        AddIdleTimerCommands(list);
    }

    private bool IsOnBreak() =>
        _timer.PomodoroModeEnabled &&
        (_timer.CurrentPomodoroState == PomodoroState.ShortBreak || _timer.CurrentPomodoroState == PomodoroState.LongBreak);

    private bool HasResumableSession() =>
        _timer.Elapsed > TimeSpan.Zero || (_timer.PomodoroModeEnabled && _timer.CurrentPomodoroState != PomodoroState.Idle);

    private bool HasActiveOrResumableSession() =>
        _timer.IsRunning || HasResumableSession();

    private void AddRunningTimerCommands(List<CommandItem> list)
    {
        list.Add(CreateStopCommand(SuggestedCategory) with { ShortcutBadge = ShortcutS });
        list.Add(CreatePauseCommand(SuggestedCategory));
        list.Add(CreateResetCommand(SuggestedCategory));

        if (IsOnBreak())
        {
            AddSkipBreakCommand(list, Loc.Board["Skip break and resume work"], Loc.Board["End break early and start next Pomodoro work interval"]);
        }
    }

    private void AddPausedBreakCommands(List<CommandItem> list)
    {
        list.Add(new(
            Id: "timer-start-break",
            Title: Loc.Board["Start break countdown"],
            Subtitle: Loc.Board["Begin {0}, {1}", _timer.StatusLabel, GlobalTimerService.FormatTimeSpan(_timer.FocusAlertAfter ?? _timer.ShortBreakDuration)],
            Category: SuggestedCategory,
            Icon: Icons.Material.Filled.Coffee,
            ShortcutBadge: ShortcutS,
            Action: () =>
            {
                _close();
                _timer.Start();
                return Task.CompletedTask;
            },
            Keywords: [KwBreak, KwStart, KwTimer, "coffee", "rest"]));

        AddSkipBreakCommand(list, Loc.Board["Skip break and start work"], Loc.Board["Skip break and start next Pomodoro work interval immediately"]);

        list.Add(CreateStopCommand(SuggestedCategory, subtitle: Loc.Board["Reset and end the active Pomodoro cycle"]));
        list.Add(CreateResetCommand(SuggestedCategory));
    }

    private void AddPausedResumeCommands(List<CommandItem> list)
    {
        list.Add(CreateResumeCommand(SuggestedCategory));
        list.Add(CreateStopCommand(SuggestedCategory));
        list.Add(CreateResetCommand(SuggestedCategory));
    }

    private void AddIdleTimerCommands(List<CommandItem> list)
    {
        var targetDesc = string.IsNullOrWhiteSpace(_timer.TargetId)
            ? Loc.Board["empty session"]
            : Loc.Board["target: {0}", _timer.TargetId];

        list.Add(CreateSetupCommand(SuggestedCategory));

        list.Add(new(
            Id: "timer-start-pomodoro",
            Title: Loc.Board["Quick start Pomodoro"],
            Subtitle: Loc.Board["Start {0}m Pomodoro work interval, {1}", _timer.WorkDuration.TotalMinutes.ToString("0", System.Globalization.CultureInfo.CurrentCulture), targetDesc],
            Category: SuggestedCategory,
            Icon: Icons.Material.Filled.Timelapse,
            ShortcutBadge: "P",
            Action: StartPomodoroSessionAsync,
            Keywords: [KwPomodoro, KwComodoro, KwModraw, "quick start pomodoro", KwStart, KwFocus, KwVirtualSession]));

        list.Add(new(
            Id: "timer-start",
            Title: Loc.Board["Start Stopwatch session"],
            Subtitle: Loc.Board["Start open stopwatch focus session, {0}", targetDesc],
            Category: SuggestedCategory,
            Icon: Icons.Material.Filled.PlayArrow,
            ShortcutBadge: ShortcutS,
            Action: async () =>
            {
                _close();
                _timer.PomodoroModeEnabled = false;
                _timer.Start();
                var tName = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
                await _notifier.NotifyAsync(Loc.Board["Stopwatch session started for '{0}'.", tName], Severity.Info);
            },
            Keywords: [KwTimer, KwStart, KwStopwatch, KwOpen, KwFocus, KwSession]));
    }

    private void AddSkipBreakCommand(List<CommandItem> list, string title, string subtitle)
    {
        list.Add(new(
            Id: "timer-skip-break",
            Title: title,
            Subtitle: subtitle,
            Category: SuggestedCategory,
            Icon: Icons.Material.Filled.SkipNext,
            Action: async () =>
            {
                _close();
                _timer.TransitionToWork();
                _timer.Start();
                var targetName = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
                await _notifier.NotifyAsync(Loc.Board["Break skipped. Work started for '{0}'.", targetName], Severity.Info);
            },
            Keywords: ["skip", KwBreak, KwWork, KwPomodoro]));
    }
}
#pragma warning restore S107
