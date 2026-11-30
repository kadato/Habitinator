using App.Shared.RCL.Models;

using Microsoft.AspNetCore.Components;

namespace App.Shared.RCL.Components;

public partial class TimerSettingsSection
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    protected override void ApplyModel(UserPreferences preferences)
    {
        Model = Clone(preferences);
    }

    protected override bool ValidateInputs()
    {
        Model?.Normalize();
        return true;
    }

    private void OnWorkDurationChanged(int value)
    {
        var model = Model;
        if (model is null)
        {
            return;
        }
        ClampPomodoroValue(v => model.PomodoroWorkDurationMinutes = v, 1, 180, value);
    }

    private void OnShortBreakChanged(int value)
    {
        var model = Model;
        if (model is null)
        {
            return;
        }
        ClampPomodoroValue(v => model.PomodoroShortBreakMinutes = v, 1, 60, value);
    }

    private void OnLongBreakChanged(int value)
    {
        var model = Model;
        if (model is null)
        {
            return;
        }
        ClampPomodoroValue(v => model.PomodoroLongBreakMinutes = v, 1, 120, value);
    }

    private void OnCyclesChanged(int value)
    {
        var model = Model;
        if (model is null)
        {
            return;
        }
        ClampPomodoroValue(v => model.PomodoroCyclesBeforeLongBreak = v, 1, 12, value);
    }

    private void ClampPomodoroValue(Action<int> set, int min, int max, int value)
    {
        if (Model is null)
        {
            return;
        }
        set(Math.Clamp(value, min, max));
    }

    private Task StepPomodoroAsync(Func<UserPreferences, int> get, Action<UserPreferences, int> set, int min, int max, int delta)
    {
        var model = Model;
        if (model is null)
        {
            return Task.CompletedTask;
        }
        set(model, Math.Clamp(get(model) + delta, min, max));
        return AutoSaveAsync();
    }

    private Task IncrementWorkDurationAsync() => StepPomodoroAsync(m => m.PomodoroWorkDurationMinutes, (m, v) => m.PomodoroWorkDurationMinutes = v, 1, 180, 1);
    private Task DecrementWorkDurationAsync() => StepPomodoroAsync(m => m.PomodoroWorkDurationMinutes, (m, v) => m.PomodoroWorkDurationMinutes = v, 1, 180, -1);
    private Task IncrementShortBreakAsync() => StepPomodoroAsync(m => m.PomodoroShortBreakMinutes, (m, v) => m.PomodoroShortBreakMinutes = v, 1, 60, 1);
    private Task DecrementShortBreakAsync() => StepPomodoroAsync(m => m.PomodoroShortBreakMinutes, (m, v) => m.PomodoroShortBreakMinutes = v, 1, 60, -1);
    private Task IncrementLongBreakAsync() => StepPomodoroAsync(m => m.PomodoroLongBreakMinutes, (m, v) => m.PomodoroLongBreakMinutes = v, 1, 120, 1);
    private Task DecrementLongBreakAsync() => StepPomodoroAsync(m => m.PomodoroLongBreakMinutes, (m, v) => m.PomodoroLongBreakMinutes = v, 1, 120, -1);
    private Task IncrementCyclesAsync() => StepPomodoroAsync(m => m.PomodoroCyclesBeforeLongBreak, (m, v) => m.PomodoroCyclesBeforeLongBreak = v, 1, 12, 1);
    private Task DecrementCyclesAsync() => StepPomodoroAsync(m => m.PomodoroCyclesBeforeLongBreak, (m, v) => m.PomodoroCyclesBeforeLongBreak = v, 1, 12, -1);
}
