using App.Shared.RCL.Models;

using MudBlazor;

namespace App.Shared.RCL.Services.CommandPalette;

/// <summary>Quick search shortcuts for resume, pause, stop, reset, Pomodoro, and duration queries.</summary>
internal sealed partial class TimerPaletteCommands
{
    public void AddTimerShortcutCommands(string q, List<CommandItem> results)
    {
        AddResumeShortcutCommand(q, results);
        AddPauseShortcutCommand(q, results);
        AddStopShortcutCommand(q, results);
        AddResetShortcutCommand(q, results);
        AddPomodoroShortcutCommand(q, results);
        AddDurationShortcutCommands(q, results);
    }

    private void AddResumeShortcutCommand(string q, List<CommandItem> results)
    {
        if (!q.Equals("resume", StringComparison.OrdinalIgnoreCase) || _timer.IsRunning || !HasResumableSession())
        {
            return;
        }

        results.Add(CreateResumeCommand(TimerCategory, "timer-resume-search"));
    }

    private void AddPauseShortcutCommand(string q, List<CommandItem> results)
    {
        if (!q.Equals("pause", StringComparison.OrdinalIgnoreCase) || !_timer.IsRunning)
        {
            return;
        }

        results.Add(CreatePauseCommand(TimerCategory, "timer-pause-search"));
    }

    private void AddStopShortcutCommand(string q, List<CommandItem> results)
    {
        if (!IsStopQuery(q) || !HasActiveOrResumableSession())
        {
            return;
        }

        results.Add(CreateStopCommand(TimerCategory, "timer-stop-search"));
    }

    private void AddResetShortcutCommand(string q, List<CommandItem> results)
    {
        if (!q.Equals("reset", StringComparison.OrdinalIgnoreCase) || !HasActiveOrResumableSession())
        {
            return;
        }

        results.Add(CreateResetCommand(TimerCategory, "timer-reset-search"));
    }

    private void AddPomodoroShortcutCommand(string q, List<CommandItem> results)
    {
        if (!IsPomodoroQuery(q))
        {
            return;
        }

        var targetName = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
        results.Add(new CommandItem(
            Id: "quick-start-pomodoro-search",
            Title: Loc.Board["Start Pomodoro session"],
            Subtitle: Loc.Board["Start {0}m work interval for {1}", _timer.WorkDuration.TotalMinutes.ToString("0", System.Globalization.CultureInfo.CurrentCulture), targetName],
            Category: TimerCategory,
            Icon: Icons.Material.Filled.Timelapse,
            Action: StartPomodoroSessionAsync));
    }

    private void AddDurationShortcutCommands(string q, List<CommandItem> results)
    {
        var durationMatch = System.Text.RegularExpressions.Regex.Match(
            q,
            @"^(?:timer|focus|start|session)\s+(\d{1,3})(?:m|min)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(250));
        if (!durationMatch.Success || !int.TryParse(durationMatch.Groups[1].Value, out var parsedMinutes) || parsedMinutes <= 0)
        {
            return;
        }

        var targetName = string.IsNullOrWhiteSpace(_timer.TargetId) ? GeneralSessionLabel : _timer.TargetId;
        results.Add(new CommandItem(
            Id: $"quick-start-duration-{parsedMinutes}",
            Title: Loc.Board["Start {0}-minute focus session", parsedMinutes],
            Subtitle: Loc.Board["Start focus timer immediately with alert after {0} minutes for '{1}'", parsedMinutes, targetName],
            Category: TimerCategory,
            Icon: Icons.Material.Filled.PlayArrow,
            Action: async () =>
            {
                _close();
                _timer.PomodoroModeEnabled = false;
                _timer.FocusAlertAfter = TimeSpan.FromMinutes(parsedMinutes);
                _timer.Start();
                await _notifier.NotifyAsync(Loc.Board["Started {0}-minute focus session for '{1}'.", parsedMinutes, targetName], Severity.Info, CancellationToken.None);
            }));

        results.Add(new CommandItem(
            Id: $"quick-set-alert-{parsedMinutes}",
            Title: Loc.Board["Set alert milestone to {0} minutes", parsedMinutes],
            Subtitle: Loc.Board["Configure time's up alert milestone without starting timer"],
            Category: TimerCategory,
            Icon: Icons.Material.Filled.HourglassTop,
            Action: async () =>
            {
                _close();
                _timer.PomodoroModeEnabled = false;
                _timer.FocusAlertAfter = TimeSpan.FromMinutes(parsedMinutes);
                await _notifier.NotifyAsync(Loc.Board["Focus duration set to {0} minutes.", parsedMinutes], Severity.Info, CancellationToken.None);
            }));
    }

    private static bool IsStopQuery(string q) =>
        q.Equals("stop", StringComparison.OrdinalIgnoreCase) ||
        q.Equals("log", StringComparison.OrdinalIgnoreCase) ||
        q.Equals("lock", StringComparison.OrdinalIgnoreCase);

    private static bool IsPomodoroQuery(string q) =>
        q.Equals("pomodoro", StringComparison.OrdinalIgnoreCase) ||
        q.Equals("comodoro", StringComparison.OrdinalIgnoreCase) ||
        q.Equals("modraw", StringComparison.OrdinalIgnoreCase) ||
        q.Equals("pomo", StringComparison.OrdinalIgnoreCase);
}
