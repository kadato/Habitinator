using App.Shared.RCL.Models;

using Microsoft.AspNetCore.Components;

namespace App.Shared.RCL.Components;

public partial class TimerSettingsSection
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    private sealed record PomodoroField(
        string LabelKey,
        string? UnitKey,
        string ValueAriaLabelKey,
        string DecreaseAriaLabelKey,
        string IncreaseAriaLabelKey,
        int Min,
        int Max,
        Func<UserPreferences, int> Get,
        Action<UserPreferences, int> Set);

    private static readonly PomodoroField[] PomodoroFields =
    [
        new(
            "Work duration",
            "minutes",
            "Work duration in minutes",
            "Decrease work duration",
            "Increase work duration",
            1,
            180,
            preferences => preferences.PomodoroWorkDurationMinutes,
            (preferences, value) => preferences.PomodoroWorkDurationMinutes = value),
        new(
            "Short break",
            "minutes",
            "Short break in minutes",
            "Decrease short break",
            "Increase short break",
            1,
            60,
            preferences => preferences.PomodoroShortBreakMinutes,
            (preferences, value) => preferences.PomodoroShortBreakMinutes = value),
        new(
            "Long break",
            "minutes",
            "Long break in minutes",
            "Decrease long break",
            "Increase long break",
            1,
            120,
            preferences => preferences.PomodoroLongBreakMinutes,
            (preferences, value) => preferences.PomodoroLongBreakMinutes = value),
        new(
            "Sessions before long break",
            null,
            "Sessions before long break",
            "Decrease sessions before long break",
            "Increase sessions before long break",
            1,
            12,
            preferences => preferences.PomodoroCyclesBeforeLongBreak,
            (preferences, value) => preferences.PomodoroCyclesBeforeLongBreak = value)
    ];

    protected override void ApplyModel(UserPreferences preferences)
    {
        Model = Clone(preferences);
    }

    protected override bool ValidateInputs()
    {
        Model?.Normalize();
        return true;
    }

    private void OnPomodoroValueChanged(PomodoroField field, int value)
    {
        if (Model is null)
        {
            return;
        }

        field.Set(Model, Math.Clamp(value, field.Min, field.Max));
    }

    private Task StepPomodoroAsync(PomodoroField field, int delta)
    {
        var model = Model;
        if (model is null)
        {
            return Task.CompletedTask;
        }

        field.Set(model, Math.Clamp(field.Get(model) + delta, field.Min, field.Max));
        return AutoSaveAsync();
    }
}
