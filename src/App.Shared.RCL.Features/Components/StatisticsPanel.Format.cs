#pragma warning disable S1144, S4487, S2325, IDE0051, IDE0052, S8949, S6966, IDE0011, CA1859 // Unused/private members are used by the Razor markup part. Flagged methods use services injected there.
using System.Globalization;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

using MudBlazor;

namespace App.Shared.RCL.Components;

/// <summary>Presentation helpers for labels, heatmap cells, KPI cards, and formatted values.</summary>
public partial class StatisticsPanel
{
    private Dictionary<string, object> GetConsistencyTabAttrs(string tab) => new()
    {
        ["aria-pressed"] = _consistencyTab == tab ? "true" : "false"
    };

    private static string HabitActiveRatioLabel(int activeDays, int periodDays)
    {
        var percent = periodDays <= 0 ? 0 : (int)Math.Round(100.0 * activeDays / periodDays);
        return $"{activeDays} of {periodDays} days, {percent}%";
    }

    private static string? ItemFocusLabel(int focusMinutes) =>
        focusMinutes > 0 ? $"{FormatFocus(focusMinutes)} focus" : null;

    private static string? HabitGoalLabel(HabitContributionGraphDto habit) =>
        HabitGoal.Label(habit.TargetCount, habit.ResetPeriod);

    private static string HabitGoalTitle(HabitContributionGraphDto habit) =>
        HabitGoal.Description(habit.TargetCount, habit.ResetPeriod);

    private static string? HabitScheduleLabel(HabitContributionGraphDto habit) =>
        HabitSchedule.HasSchedule(habit.Weekdays) ? HabitSchedule.Label(habit.Weekdays) : null;

    private (string Label, string Tooltip) GetDailyRatio(DailyContributionGraphDto daily)
    {
        if (_dailyRatioCache.TryGetValue(daily.BoardItemId, out var cached))
        {
            return cached;
        }

        var active = 0;
        var total = 0;
        foreach (var c in daily.Heatmap)
        {
            if (!c.InDataRange)
            {
                continue;
            }

            total++;
            if (c.Count > 0)
            {
                active++;
            }
        }

        var percent = total <= 0 ? 0 : (int)Math.Round(100.0 * active / total);
        var label = $"{active} of {total} days, {percent}%";
        var dayWord = active == 1 ? "day" : "days";
        var tooltip = $"{active} active {dayWord} of {total} in this period";
        var result = (label, tooltip);
        _dailyRatioCache[daily.BoardItemId] = result;
        return result;
    }

    private string GetDailyRatioLabel(DailyContributionGraphDto daily) => GetDailyRatio(daily).Label;

    private string GetDailyRatioTooltip(DailyContributionGraphDto daily) => GetDailyRatio(daily).Tooltip;

    private void ShowAllConsistency()
    {
        _visibleConsistencyCount = int.MaxValue;
    }

    private string ActivityHeatmapCellClass(ActivityHeatmapCellDto cell)
    {
        return $"stats-heatmap-day-btn stats-cell stats-lvl-{cell.Intensity}{(IsHeatmapToday(cell.Date) ? " stats-heatmap-day--today" : "")}";
    }

    private string DailyHeatmapCellClass(ActivityHeatmapCellDto cell)
    {
        var cls = $"stats-cell stats-lvl-{cell.Intensity}{(IsHeatmapToday(cell.Date) ? " stats-heatmap-day--today" : "")}";
        if (cell.InDataRange && cell.Due)
        {
            cls += " stats-daily-due";
        }

        return cls;
    }

    private string HabitHeatmapCellClass(ActivityHeatmapCellDto cell)
    {
        return $"stats-cell stats-lvl-{cell.Intensity}{(IsHeatmapToday(cell.Date) ? " stats-heatmap-day--today" : "")}";
    }

    private string TitleWithTodayPrefix(DateOnly date, string baseTitle)
    {
        return IsHeatmapToday(date) ? $"Today, {baseTitle}" : baseTitle;
    }

    private string HabitHeatmapDayTitle(DateOnly date, int count)
    {
        var logs = count == 1 ? "1 log" : $"{count} logs";
        var baseTitle = $"{DateFormatService.Format(date)}: {logs} - view details";
        return TitleWithTodayPrefix(date, baseTitle);
    }

    private string SelectedPeriodLabel =>
        _periodOptions?.FirstOrDefault(o => o.Key == _selectedPeriodKey)?.Label ?? _selectedPeriodKey;

    private static string GetDailyStreakTooltip(DailyContributionGraphDto daily) =>
        $"Current streak: {daily.CurrentStreak} days. Previous streak: {daily.PreviousStreak} days. Longest streak: {daily.LongestStreak} days.";

    private static string FormatBusiestDayDetail(DateOnly day, int eventCount)
    {
        var weekday = day.ToString("dddd", CultureInfo.InvariantCulture);
        var eventsLabel = eventCount == 1 ? "1 event" : $"{eventCount} events";
        return $"{weekday}, {eventsLabel}";
    }

    private static string FormatFocus(int totalMinutes)
    {
        if (totalMinutes <= 0)
        {
            return "-";
        }

        if (totalMinutes < 60)
        {
            return $"{totalMinutes} min";
        }

        return $"{totalMinutes / 60}h {totalMinutes % 60}m";
    }

    private string FormatRange(DateOnly from, DateOnly to) => $"{DateFormatService.Format(from)} - {DateFormatService.Format(to)}";

    private static string GetWeeklyDeltaClass(int percentChange) =>
        percentChange >= 0 ? "stats-weekly-tile__delta stats-weekly-tile__delta--up" : "stats-weekly-tile__delta stats-weekly-tile__delta--down";

    private string FormatWeekBarTooltip(ActivityWeekBarDto w) =>
        $"{DateFormatService.Format(w.WeekStart)} week: {w.EventCount} events, {w.FocusMinutes} min focus";

    private async Task ShowWeekBarValueAsync(ActivityWeekBarDto w)
    {
        try
        {
            await Notifier.NotifyAsync(FormatWeekBarTooltip(w), Severity.Info);
        }
        catch
        {
            // The toast is best effort. The chart still shows the value.
        }
    }

    private static string FormatHabitRatioTooltip(int activeDayCount, int periodDayCount)
    {
        var label = activeDayCount == 1 ? "day" : "days";
        return $"{activeDayCount} active {label} of {periodDayCount} in this period";
    }

    private static string GetHabitStreakTooltip(HabitContributionGraphDto habit)
    {
        var goal = habit.TargetCount is > 0
            ? $"at least {habit.TargetCount} positive logs per {HabitGoal.PeriodUnit(habit.ResetPeriod)}"
            : "at least one positive log";
        var schedule = HabitSchedule.HasSchedule(habit.Weekdays) && habit.ResetPeriod == HabitResetPeriod.Daily
            ? $" Only scheduled days ({HabitSchedule.Label(habit.Weekdays)}) count."
            : string.Empty;
        return $"Streaks count consecutive {HabitGoal.PeriodUnitPlural(habit.ResetPeriod)} with {goal}.{schedule} " +
               $"Current {habit.CurrentStreak}, previous {habit.PreviousStreak}, longest {habit.LongestStreak}. " +
               $"Goals met {habit.PeriodsMet} of {habit.PeriodsElapsed}.";
    }

    private bool IsHeatmapToday(DateOnly date) => date == _heatmapToday;

    private string HeatmapDayTitle(DateOnly date, int count)
    {
        var baseTitle = $"{DateFormatService.Format(date)}: {count} events - view details";
        return TitleWithTodayPrefix(date, baseTitle);
    }

    private string DailyHeatmapDayTitle(ActivityHeatmapCellDto cell)
    {
        if (cell.Count > 0)
        {
            var done = $"{cell.Count} complete(s)";
            var doneTitle = cell.Due ? done : $"{done}, not due";
            return TitleWithTodayPrefix(cell.Date, $"{DateFormatService.Format(cell.Date)}: {doneTitle}");
        }

        var status = cell.Due ? "due, not done" : "not due";
        return TitleWithTodayPrefix(cell.Date, $"{DateFormatService.Format(cell.Date)}: {status}");
    }

    private sealed record KpiDescriptor(
        string CardAccent,
        string Icon,
        string CardLabel,
        Func<string> CardValue,
        Func<string> CardDetail);

    private KpiDescriptor[] Kpis(ActivityDashboardDto data) =>
    [
        CreateFocusKpi(data),
        CreatePeakKpi(data),
        CreateStreakKpi()
    ];

    private static KpiDescriptor CreateFocusKpi(ActivityDashboardDto data)
    {
        var formatted = FormatFocus(data.TotalFocusMinutes);
        return new KpiDescriptor(
            "stats-kpi-card--focus",
            Icons.Material.Filled.Timer,
            "Focus time",
            () => formatted,
            () => "From focus timer sessions");
    }

    private KpiDescriptor CreatePeakKpi(ActivityDashboardDto data)
    {
        var busiestDay = data.BusiestDay.GetValueOrDefault();
        var hasPeak = data.BusiestDay.HasValue && data.MaxDayCount > 0;
        return new KpiDescriptor(
            "stats-kpi-card--peak",
            Icons.Material.Filled.TrendingUp,
            "Busiest day",
            () => hasPeak ? DateFormatService.Format(busiestDay) : "-",
            () => hasPeak ? FormatBusiestDayDetail(busiestDay, data.MaxDayCount) : "No activity in range");
    }

    private KpiDescriptor CreateStreakKpi()
    {
        var hasStreak = _bestStreakDays > 0;
        var streakDays = _bestStreakDays;
        var streakTitle = _bestStreakTitle;

        return new KpiDescriptor(
            "stats-kpi-card--streak",
            Icons.Material.Filled.Whatshot,
            "Longest streak",
            () => hasStreak ? $"{streakDays} days" : "-",
            () => hasStreak ? streakTitle ?? "" : "No active streaks yet");
    }
}
