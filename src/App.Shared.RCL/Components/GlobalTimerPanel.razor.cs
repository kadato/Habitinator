#pragma warning disable S2325, S8949 // Flagged methods use the injected TimerService, parameters, or fields declared in the Razor part; Sonar sees this code-behind file in isolation.
using System.Globalization;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

using MudBlazor;

namespace App.Shared.RCL.Components;

public partial class GlobalTimerPanel : IDisposable
{
    [Inject] public ILogger<GlobalTimerPanel>? Logger { get; set; }

    [Inject] public ILocalSettingsStore SettingsStore { get; set; } = null!;

    private TimerSessionStore? _sessionStore;
    private Task<IEnumerable<string>> SearchSessionTargetsAsync(string value, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(Enumerable.Empty<string>());
        }

        return Task.FromResult(SearchSessionTargets(value));
    }

    protected override async Task OnInitializedAsync()
    {
        _expanded = IsSessionActive;
        TimerService.StateChanged += OnTimerStateChanged;

        try
        {
            var prefs = await PreferencesService.GetFastAsync();
            TimerService.WorkDuration = TimeSpan.FromMinutes(prefs.PomodoroWorkDurationMinutes);
            TimerService.ShortBreakDuration = TimeSpan.FromMinutes(prefs.PomodoroShortBreakMinutes);
            TimerService.LongBreakDuration = TimeSpan.FromMinutes(prefs.PomodoroLongBreakMinutes);
            TimerService.IntervalsBeforeLongBreak = prefs.PomodoroCyclesBeforeLongBreak;
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "Timer preferences load failed. The panel uses defaults.");
        }

        _sessionStore = new TimerSessionStore(SettingsStore, null);
        if (_sessionStore.TryRestore(TimerService))
        {
            _expanded = true;
        }

        TimerService.StateChanged += PersistTimerSession;
    }

    protected override void OnParametersSet()
    {
        if (HasSessionTargetInputsChanged())
        {
            RebuildSessionTargetOptions();
        }
        var wasRunning = _wasRunning;
        SyncTimerFieldsFromServiceIfNeeded();

        if (TimerService.IsRunning && !wasRunning)
        {
            _expanded = true; // Auto-expand when timer starts
        }
    }

    private void SyncFocusDurationFromServiceIfChanged()
    {
        if (_focusDurationFieldInitialized && TimerService.FocusAlertAfter == _lastSyncedFocusAlertAfter)
        {
            return;
        }

        _focusDurationFieldInitialized = true;
        _lastSyncedFocusAlertAfter = TimerService.FocusAlertAfter;
        _focusDurationText = FocusDurationInput.FormatForField(TimerService.FocusAlertAfter);
        _focusDurationParseError = false;
    }

    private void SyncTimerFieldsFromServiceIfNeeded()
    {
        var key = (TimerService.TargetId, TimerService.TargetType, TimerService.BoardItemId);
        if (!_sessionTargetFieldInitialized || key != _lastSyncedSessionTarget)
        {
            _lastSyncedSessionTarget = key;
            _sessionTargetFieldInitialized = true;
            _sessionTargetText = FormatTargetForField(TimerService);
        }

        SyncFocusDurationFromServiceIfChanged();

        _wasRunning = TimerService.IsRunning;
    }

    private void OnFocusDurationBlur()
    {
        ApplyFocusDurationFromText();
    }

    private void OnFocusDurationKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape" && _showFocusHelp)
        {
            _showFocusHelp = false;
            return;
        }

        if (e.Key is "Enter" or "NumpadEnter")
        {
            ApplyFocusDurationFromText();
        }
    }

    private void ApplyFocusDurationFromText()
    {
        if (string.IsNullOrWhiteSpace(_focusDurationText))
        {
            TimerService.FocusAlertAfter = null;
            _focusDurationText = string.Empty;
            _focusDurationParseError = false;
            _lastSyncedFocusAlertAfter = null;
            return;
        }

        if (!FocusDurationInput.TryParse(_focusDurationText, out var parsed)
            || parsed is null
            || parsed <= TimeSpan.Zero)
        {
            _focusDurationParseError = true;
            return;
        }

        _focusDurationParseError = false;
        TimerService.FocusAlertAfter = parsed;
        _focusDurationText = FocusDurationInput.FormatForField(parsed);
        _lastSyncedFocusAlertAfter = parsed;
    }

    private void OnTimerStateChanged()
    {
        _ = InvokeAsync(() =>
        {
            var wasRunning = _wasRunning;
            SyncTimerFieldsFromServiceIfNeeded();
            if (TimerService.IsRunning && !wasRunning)
            {
                _expanded = true;
            }
            StateHasChanged();
        });
    }

    private IReadOnlyList<BoardItem>? _lastHabitsRef;
    private IReadOnlyList<BoardItem>? _lastDailiesRef;
    private IReadOnlyList<BoardItem>? _lastTodosRef;
    private int _lastHabitsCount = -1;
    private int _lastDailiesCount = -1;
    private int _lastTodosCount = -1;
    private int _lastBoardListsVersion = int.MinValue;

    private bool HasSessionTargetInputsChanged()
    {
        // The board bumps a version on every list replacement. Use it when present so a
        // snapshot patch does not rebuild the option list on each tap. Without a version,
        // tests and previews fall back to the reference and count check.
        if (BoardListsVersion != 0)
        {
            if (BoardListsVersion == _lastBoardListsVersion)
            {
                return false;
            }

            _lastBoardListsVersion = BoardListsVersion;
            return true;
        }

        if (!ReferenceEquals(_lastHabitsRef, Habits) || (Habits?.Count ?? 0) != _lastHabitsCount
            || !ReferenceEquals(_lastDailiesRef, Dailies) || (Dailies?.Count ?? 0) != _lastDailiesCount
            || !ReferenceEquals(_lastTodosRef, Todos) || (Todos?.Count ?? 0) != _lastTodosCount)
        {
            _lastHabitsRef = Habits;
            _lastDailiesRef = Dailies;
            _lastTodosRef = Todos;
            _lastHabitsCount = Habits?.Count ?? 0;
            _lastDailiesCount = Dailies?.Count ?? 0;
            _lastTodosCount = Todos?.Count ?? 0;
            return true;
        }
        return false;
    }

    private readonly List<(BoardSection Section, Guid Id, string Title)> _lastTargetSignature = [];
    private bool _hasDuplicateTargetTitles;

    private bool AreSessionTargetEntriesUnchanged()
    {
        if (_hasDuplicateTargetTitles || (_lastTargetSignature.Count == 0 && (Habits.Count + Dailies.Count + Todos.Count) == 0))
        {
            return false;
        }

        var total = Habits.Count + Dailies.Count + Todos.Count;
        if (total != _lastTargetSignature.Count)
        {
            return false;
        }

        var idx = 0;
        foreach (var h in Habits)
        {
            var entry = _lastTargetSignature[idx++];
            if (entry.Section != BoardSection.Habit || entry.Id != h.Id || !string.Equals(entry.Title, h.Title, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var d in Dailies)
        {
            var entry = _lastTargetSignature[idx++];
            if (entry.Section != BoardSection.Daily || entry.Id != d.Id || !string.Equals(entry.Title, d.Title, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var t in Todos)
        {
            var entry = _lastTargetSignature[idx++];
            if (entry.Section != BoardSection.Todo || entry.Id != t.Id || !string.Equals(entry.Title, t.Title, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void RebuildSessionTargetOptions()
    {
        if (AreSessionTargetEntriesUnchanged())
        {
            return;
        }

        _sessionLabelToTarget.Clear();
        _lastTargetSignature.Clear();
        _hasDuplicateTargetTitles = false;

        var total = Habits.Count + Dailies.Count + Todos.Count;
        var all = new List<(BoardSection Section, BoardItem Item)>(total);
        _lastTargetSignature.EnsureCapacity(total);
        foreach (var h in Habits)
        {
            all.Add((BoardSection.Habit, h));
            _lastTargetSignature.Add((BoardSection.Habit, h.Id, h.Title));
        }

        foreach (var d in Dailies)
        {
            all.Add((BoardSection.Daily, d));
            _lastTargetSignature.Add((BoardSection.Daily, d.Id, d.Title));
        }

        foreach (var t in Todos)
        {
            all.Add((BoardSection.Todo, t));
            _lastTargetSignature.Add((BoardSection.Todo, t.Id, t.Title));
        }

        var groups = all
            .GroupBy(x => x.Item.Title, StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            var disambiguate = g.Count() > 1;
            if (disambiguate)
            {
                _hasDuplicateTargetTitles = true;
            }
            foreach (var (section, item) in g
                         .OrderBy(x => x.Section)
                         .ThenBy(x => x.Item.Id))
            {
                var st = section.ToString();
                var key = disambiguate
                    ? item.Title + ", " + st
                    : item.Title;
                if (_sessionLabelToTarget.ContainsKey(key))
                {
                    var detail = DuplicateDetail(item);
                    var candidate = detail is null ? key : key + ", " + detail;
                    var n = 2;
                    while (_sessionLabelToTarget.ContainsKey(candidate))
                    {
                        candidate = key + ", " + n;
                        n++;
                    }

                    key = candidate;
                }

                _sessionLabelToTarget[key] = (st, item.Title, item.Id);
            }
        }
    }

    private string FormatTargetForField(GlobalTimerService timer)
    {
        if (string.IsNullOrEmpty(timer.TargetId))
        {
            return string.Empty;
        }

        if (timer.TargetType is "Session" or null)
        {
            return timer.TargetId;
        }

        if (timer.TargetType is "Habit" or "Daily" or "Todo")
        {
            foreach (var k in _sessionLabelToTarget.Keys)
            {
                if (_sessionLabelToTarget.TryGetValue(
                        k,
                        out var m)
                    && m.TargetType == timer.TargetType
                    && m.TargetTitle == timer.TargetId
                    && (timer.BoardItemId is null || m.ItemId == timer.BoardItemId))
                {
                    return k;
                }
            }
        }

        return timer.TargetId;
    }

    private string GetTimerTargetLeadIcon()
    {
        if (string.IsNullOrEmpty(TimerService.TargetId))
        {
            return Icons.Material.Outlined.Label;
        }

        if (string.IsNullOrEmpty(TimerService.TargetType) || TimerService.TargetType == "Session")
        {
            return BoardSectionVisuals.GetMudIconForTargetType("Session");
        }

        return BoardSectionVisuals.GetMudIconForTargetType(TimerService.TargetType);
    }

    private static string? DuplicateDetail(BoardItem item) => item switch
    {
        TodoItem { TodoDueDate: { } due } => Loc.Board["Due {0}", due.ToString("d", CultureInfo.CurrentCulture)],
        HabitItem habit => "×" + habit.Counter.ToString(CultureInfo.CurrentCulture),
        DailyItem daily => Loc.Board["streak {0}", daily.Counter.ToString(CultureInfo.CurrentCulture)],
        _ => null
    };

    private IEnumerable<string> SearchSessionTargets(string value)
    {
        if (_sessionLabelToTarget.Count == 0)
        {
            return Array.Empty<string>();
        }

        var v = value.Trim();
        if (v.Length == 0)
        {
            return _sessionLabelToTarget.Keys;
        }

        return _sessionLabelToTarget.Keys.Where(s =>
        {
            if (s.Contains(v, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return _sessionLabelToTarget.TryGetValue(s, out var row)
                   && row.TargetTitle.Contains(v, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void OnSessionTargetValueChanged(string? value)
    {
        var text = value ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            TimerService.SetManualTarget(null);
        }
        else if (_sessionLabelToTarget.TryGetValue(text, out var mapped))
        {
            TimerService.SelectTarget(mapped.TargetType, mapped.TargetTitle, mapped.ItemId);
        }
        else
        {
            TimerService.SetManualTarget(text);
        }

        _sessionTargetText = FormatTargetForField(TimerService);
        _lastSyncedSessionTarget = (TimerService.TargetId, TimerService.TargetType, TimerService.BoardItemId);
        _sessionTargetFieldInitialized = true;
    }

    private void Start()
    {
        if (!CanStart)
        {
            return;
        }

        TimerService.Start();
        _wasRunning = true;
    }

    private void Pause()
    {
        TimerService.Pause();
        _wasRunning = false;
    }

    private void Reset()
    {
        TimerService.ResetSession();
    }

    private void SkipBreak()
    {
        TimerService.TransitionToWork();
        StateHasChanged();
    }

    private void OnPomodoroModeToggleChanged(bool enabled)
    {
        TimerService.PomodoroModeEnabled = enabled;
        if (enabled)
        {
            TimerService.ResetPomodoroSession();
        }
        else
        {
            TimerService.Reset();
        }
        _lastSyncedFocusAlertAfter = TimerService.FocusAlertAfter;
        _focusDurationText = FocusDurationInput.FormatForField(TimerService.FocusAlertAfter);
    }

    private string GetNextPomodoroLabelAndDuration()
    {
        var nextState = TimerService.CurrentPomodoroState switch
        {
            PomodoroState.Idle => Loc.Board["Work"],
            PomodoroState.Work => (TimerService.CompletedWorkIntervalsCount + 1) % TimerService.IntervalsBeforeLongBreak == 0 ? Loc.Board["Long Break"] : Loc.Board["Short Break"],
            PomodoroState.ShortBreak => Loc.Board["Work"],
            PomodoroState.LongBreak => Loc.Board["Work"],
            _ => Loc.Board["Work"]
        };

        var nextDuration = TimerService.CurrentPomodoroState switch
        {
            PomodoroState.Idle => TimerService.WorkDuration,
            PomodoroState.Work => (TimerService.CompletedWorkIntervalsCount + 1) % TimerService.IntervalsBeforeLongBreak == 0 ? TimerService.LongBreakDuration : TimerService.ShortBreakDuration,
            PomodoroState.ShortBreak => TimerService.WorkDuration,
            PomodoroState.LongBreak => TimerService.WorkDuration,
            _ => TimerService.WorkDuration
        };

        return Loc.Board["{0}: {1}", nextState, GlobalTimerService.FormatTimeSpan(nextDuration)];
    }

    private string GetPomodoroCycleTitle() =>
        Loc.Board["Work lasts {0}. Short break lasts {1}. Long break lasts {2} every {3}. If you stop a work session, the timer logs the session to the board target.",
            GlobalTimerService.FormatTimeSpan(TimerService.WorkDuration),
            GlobalTimerService.FormatTimeSpan(TimerService.ShortBreakDuration),
            GlobalTimerService.FormatTimeSpan(TimerService.LongBreakDuration),
            TimerService.IntervalsBeforeLongBreak];

    private int GetCompletedInCurrentCycle()
    {
        if (TimerService.IntervalsBeforeLongBreak <= 0)
        {
            return 0;
        }

        var count = TimerService.CompletedWorkIntervalsCount % TimerService.IntervalsBeforeLongBreak;
        if (count == 0 && TimerService.CompletedWorkIntervalsCount > 0 && TimerService.CurrentPomodoroState == PomodoroState.LongBreak)
        {
            return TimerService.IntervalsBeforeLongBreak;
        }
        return count;
    }

    private async Task StopAndLog()
    {
        var elapsed = TimerService.Stop();
        if (elapsed > TimeSpan.Zero)
        {
            await OnLogSaved.InvokeAsync(elapsed);
        }
        TimerService.ClearTargetAndFocus();
        _sessionTargetText = string.Empty;
        _lastSyncedSessionTarget = (null, null, null);
        _focusDurationText = string.Empty;
        _lastSyncedFocusAlertAfter = null;
        _focusDurationFieldInitialized = true;
        _wasRunning = false;
    }

    private void ToggleExpanded()
    {
        _expanded = !_expanded;
    }

    private string GetCompletedPomodoroTitle() =>
        Loc.Board["Completed: {0} total, {1} of {2} in current cycle", TimerService.CompletedWorkIntervalsCount, GetCompletedInCurrentCycle(), TimerService.IntervalsBeforeLongBreak];

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void PersistTimerSession() => _sessionStore?.Save(TimerService);

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }

        TimerService.StateChanged -= OnTimerStateChanged;
        TimerService.StateChanged -= PersistTimerSession;
    }
}
