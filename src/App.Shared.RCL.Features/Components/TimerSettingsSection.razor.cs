using App.Shared.RCL.Models;

using Microsoft.AspNetCore.Components;

namespace App.Shared.RCL.Components;

public partial class TimerSettingsSection
{
    [Parameter]
    public bool ShowTitle { get; set; } = true;

    private sealed record PomodoroField(
        string Label,
        string? Unit,
        string ValueAriaLabel,
        string DecreaseAriaLabel,
        string IncreaseAriaLabel,
        int Min,
        int Max,
        Func<UserPreferences, int> Get,
        Action<UserPreferences, int> Set);

    private static IReadOnlyList<PomodoroField> PomodoroFields =>
    [
        new(
            Loc.Settings["Work duration"],
            Loc.Settings["minutes"],
            Loc.Settings["Work duration in minutes"],
            Loc.Settings["Decrease work duration"],
            Loc.Settings["Increase work duration"],
            1,
            180,
            preferences => preferences.PomodoroWorkDurationMinutes,
            (preferences, value) => preferences.PomodoroWorkDurationMinutes = value),
        new(
            Loc.Settings["Short break"],
            Loc.Settings["minutes"],
            Loc.Settings["Short break in minutes"],
            Loc.Settings["Decrease short break"],
            Loc.Settings["Increase short break"],
            1,
            60,
            preferences => preferences.PomodoroShortBreakMinutes,
            (preferences, value) => preferences.PomodoroShortBreakMinutes = value),
        new(
            Loc.Settings["Long break"],
            Loc.Settings["minutes"],
            Loc.Settings["Long break in minutes"],
            Loc.Settings["Decrease long break"],
            Loc.Settings["Increase long break"],
            1,
            120,
            preferences => preferences.PomodoroLongBreakMinutes,
            (preferences, value) => preferences.PomodoroLongBreakMinutes = value),
        new(
            Loc.Settings["Sessions before long break"],
            null,
            Loc.Settings["Sessions before long break"],
            Loc.Settings["Decrease sessions before long break"],
            Loc.Settings["Increase sessions before long break"],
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
