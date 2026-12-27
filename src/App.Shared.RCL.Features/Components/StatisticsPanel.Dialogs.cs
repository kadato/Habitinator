#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
using App.Shared.RCL.Components.Dialogs;
using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using Microsoft.AspNetCore.Components;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>Opens the day detail and heatmap dialogs, and maps heatmap cells back to dates.</summary>
public partial class StatisticsPanel
{
    private Dictionary<(int Row, int Col), ActivityHeatmapCellDto> GetDailyCellIndex(DailyContributionGraphDto daily) =>
        GetCellIndex(_dailyCellIndices, daily.BoardItemId, daily.Heatmap);

    private Dictionary<(int Row, int Col), ActivityHeatmapCellDto> GetHabitCellIndex(HabitContributionGraphDto habit) =>
        GetCellIndex(_habitCellIndices, habit.BoardItemId, habit.Heatmap);

    private static Dictionary<(int Row, int Col), ActivityHeatmapCellDto> GetCellIndex(
        Dictionary<Guid, Dictionary<(int Row, int Col), ActivityHeatmapCellDto>> cache,
        Guid boardItemId,
        IReadOnlyList<ActivityHeatmapCellDto> heatmap)
    {
        if (cache.TryGetValue(boardItemId, out var map))
        {
            return map;
        }

        map = heatmap.ToDictionary(x => (x.DayRow, x.WeekCol));
        cache[boardItemId] = map;
        return map;
    }

    private async Task OpenDayDetailAsync(DateOnly date)
    {
        var filterTag = string.IsNullOrEmpty(_tagFilter) ? null : _tagFilter;
        await ShowMutatingDialogAsync<ActivityDayDetailDialog>(onMutated => new DialogParameters<ActivityDayDetailDialog>
        {
            { x => x.Date, date },
            { x => x.TagFilter, filterTag },
            { x => x.OnMutated, onMutated }
        });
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
        await ShowMutatingDialogAsync<DailyHeatmapDialog>(onMutated => new DialogParameters<DailyHeatmapDialog>
        {
            { x => x.BoardItemId, daily.BoardItemId },
            { x => x.Title, daily.Title },
            { x => x.OnMutated, onMutated }
        });
    }

    private async Task OpenDailyDayDetailAsync(DailyContributionGraphDto daily, int row, int col)
    {
        if (!GetDailyCellIndex(daily).TryGetValue((row, col), out var cell) || !cell.InDataRange)
        {
            return;
        }

        await ShowMutatingDialogAsync<ActivityDayDetailDialog>(onMutated => new DialogParameters<ActivityDayDetailDialog>
        {
            { x => x.Date, cell.Date },
            { x => x.BoardItemId, daily.BoardItemId },
            { x => x.OnMutated, onMutated }
        });
    }

    private async Task ShowMutatingDialogAsync<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)] TDialog>(Func<Action, DialogParameters<TDialog>> createParameters)
        where TDialog : IComponent
    {
        var mutated = false;
        var parameters = createParameters(() => mutated = true);
        var dialog = await DialogService.ShowAsync<TDialog>(string.Empty, parameters, DialogDefaults.Wide);
        var result = await dialog.Result;
        if (mutated || result is { Canceled: false, Data: true })
        {
            await RefreshAfterDialogAsync();
        }
    }
}
