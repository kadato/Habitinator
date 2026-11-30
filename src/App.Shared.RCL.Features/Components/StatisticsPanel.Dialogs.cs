#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>Opens the day detail and heatmap dialogs, and maps heatmap cells back to dates.</summary>
public partial class StatisticsPanel
{
    private Dictionary<(int Row, int Col), ActivityHeatmapCellDto> GetDailyCellIndex(DailyContributionGraphDto daily)
    {
        if (_dailyCellIndices.TryGetValue(daily.BoardItemId, out var map))
        {
            return map;
        }

        map = daily.Heatmap.ToDictionary(x => (x.DayRow, x.WeekCol));
        _dailyCellIndices[daily.BoardItemId] = map;
        return map;
    }

    private Dictionary<(int Row, int Col), ActivityHeatmapCellDto> GetHabitCellIndex(HabitContributionGraphDto habit)
    {
        if (_habitCellIndices.TryGetValue(habit.BoardItemId, out var map))
        {
            return map;
        }

        map = habit.Heatmap.ToDictionary(x => (x.DayRow, x.WeekCol));
        _habitCellIndices[habit.BoardItemId] = map;
        return map;
    }

    private async Task OpenDayDetailAsync(DateOnly date)
    {
        var options = DialogDefaults.Wide;
        var filterTag = string.IsNullOrEmpty(_tagFilter) ? null : _tagFilter;
        var mutated = false;
        var parameters = new DialogParameters<ActivityDayDetailDialog>
        {
            { x => x.Date, date },
            { x => x.TagFilter, filterTag },
            { x => x.OnMutated, () => mutated = true }
        };
        var dialog = await DialogService.ShowAsync<ActivityDayDetailDialog>(string.Empty, parameters, options);
        var result = await dialog.Result;
        if (mutated || result is { Canceled: false, Data: true })
        {
            await RefreshAfterDialogAsync();
        }
    }

    private async Task OpenHabitHeatmapAsync(HabitContributionGraphDto habit)
    {
        var parameters = new DialogParameters<HabitHeatmapDialog>
        {
            { x => x.BoardItemId, habit.BoardItemId },
            { x => x.Title, habit.Title },
            { x => x.ResetPeriod, habit.ResetPeriod },
            { x => x.TargetCount, habit.TargetCount }
        };
        await DialogService.ShowAsync<HabitHeatmapDialog>(string.Empty, parameters, DialogDefaults.Wide);
    }

    private async Task OpenHabitDayDetailAsync(HabitContributionGraphDto habit, int row, int col)
    {
        if (!GetHabitCellIndex(habit).TryGetValue((row, col), out var cell) || !cell.InDataRange)
        {
            return;
        }

        var parameters = new DialogParameters<ActivityDayDetailDialog>
        {
            { x => x.Date, cell.Date },
            { x => x.BoardItemId, habit.BoardItemId },
            { x => x.Section, BoardSection.Habit }
        };
        await DialogService.ShowAsync<ActivityDayDetailDialog>(string.Empty, parameters, DialogDefaults.Wide);
    }

    private async Task OpenDailyHeatmapAsync(DailyContributionGraphDto daily)
    {
        var mutated = false;
        var parameters = new DialogParameters<DailyHeatmapDialog>
        {
            { x => x.BoardItemId, daily.BoardItemId },
            { x => x.Title, daily.Title },
            { x => x.OnMutated, () => mutated = true }
        };
        var dialog = await DialogService.ShowAsync<DailyHeatmapDialog>(string.Empty, parameters, DialogDefaults.Wide);
        var result = await dialog.Result;
        if (mutated || result is { Canceled: false, Data: true })
        {
            await RefreshAfterDialogAsync();
        }
    }

    private async Task OpenDailyDayDetailAsync(DailyContributionGraphDto daily, int row, int col)
    {
        if (!GetDailyCellIndex(daily).TryGetValue((row, col), out var cell) || !cell.InDataRange)
        {
            return;
        }

        var mutated = false;
        var parameters = new DialogParameters<ActivityDayDetailDialog>
        {
            { x => x.Date, cell.Date },
            { x => x.BoardItemId, daily.BoardItemId },
            { x => x.OnMutated, () => mutated = true }
        };
        var dialog = await DialogService.ShowAsync<ActivityDayDetailDialog>(string.Empty, parameters, DialogDefaults.Wide);
        var result = await dialog.Result;
        if (mutated || result is { Canceled: false, Data: true })
        {
            await RefreshAfterDialogAsync();
        }
    }
}
