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
        return Loc.Stats["{0} of {1} days, {2}%", activeDays, periodDays, percent];
    }

    private static string? ItemFocusLabel(int focusMinutes) =>
        focusMinutes > 0 ? Loc.Stats["{0} focus", FormatFocus(focusMinutes)] : null;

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
        var label = Loc.Stats["{0} of {1} days, {2}%", active, total, percent];
        var tooltip = active == 1
            ? Loc.Stats["{0} active day of {1} in this period", active, total]
            : Loc.Stats["{0} active days of {1} in this period", active, total];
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
        return IsHeatmapToday(date) ? Loc.Stats["Today, {0}", baseTitle] : baseTitle;
    }

    private string HabitHeatmapDayTitle(DateOnly date, int count)
    {
        var logs = count == 1 ? Loc.Stats["1 log"] : Loc.Stats["{0} logs", count];
        var baseTitle = Loc.Stats["{0}: {1} - view details", DateFormatService.Format(date), logs];
        return TitleWithTodayPrefix(date, baseTitle);
    }

    private string SelectedPeriodLabel =>
        _periodOptions?.FirstOrDefault(o => o.Key == _selectedPeriodKey)?.Label ?? _selectedPeriodKey;

    private static string FormatBusiestDayDetail(DateOnly day, int eventCount)
    {
        var weekday = day.ToString("dddd", CultureInfo.CurrentCulture);
        var eventsLabel = eventCount == 1 ? Loc.Stats["1 event"] : Loc.Stats["{0} events", eventCount];
        return Loc.Stats["{0}, {1}", weekday, eventsLabel];
    }

    private static string FormatFocus(int totalMinutes)
    {
        if (totalMinutes <= 0)
        {
            return "-";
        }

        if (totalMinutes < 60)
        {
            return Loc.Stats["{0} min", totalMinutes];
        }

        return Loc.Stats["{0}h {1}m", totalMinutes / 60, totalMinutes % 60];
    }

    private string FormatRange(DateOnly from, DateOnly to) => Loc.Stats["{0} - {1}", DateFormatService.Format(from), DateFormatService.Format(to)];

    private string FormatWeekBarTooltip(ActivityWeekBarDto w) =>
        Loc.Stats["{0} week: {1} events, {2} min focus", DateFormatService.Format(w.WeekStart), w.EventCount, w.FocusMinutes];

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
        return activeDayCount == 1
            ? Loc.Stats["{0} active day of {1} in this period", activeDayCount, periodDayCount]
            : Loc.Stats["{0} active days of {1} in this period", activeDayCount, periodDayCount];
    }

    private static string GetHabitStreakTooltip(HabitContributionGraphDto habit)
    {
        var goal = habit.TargetCount is > 0
            ? Loc.Stats["at least {0} positive logs per {1}", habit.TargetCount, HabitGoal.PeriodUnit(habit.ResetPeriod)]
            : Loc.Stats["at least one positive log"];
        var schedule = HabitSchedule.HasSchedule(habit.Weekdays) && habit.ResetPeriod == HabitResetPeriod.Daily
            ? " " + Loc.Stats["Only scheduled days ({0}) count.", HabitSchedule.Label(habit.Weekdays)]
            : string.Empty;
        return Loc.Stats["Streaks count consecutive {0} with {1}.{2} Current {3}, previous {4}, longest {5}. Goals met {6} of {7}.",
                   HabitGoal.PeriodUnitPlural(habit.ResetPeriod), goal, schedule, habit.CurrentStreak, habit.PreviousStreak,
                   habit.LongestStreak, habit.PeriodsMet, habit.PeriodsElapsed];
    }

    private bool IsHeatmapToday(DateOnly date) => date == _heatmapToday;

    private string HeatmapDayTitle(DateOnly date, int count)
    {
        var baseTitle = Loc.Stats["{0}: {1} events - view details", DateFormatService.Format(date), count];
        return TitleWithTodayPrefix(date, baseTitle);
    }

    private string DailyHeatmapDayTitle(ActivityHeatmapCellDto cell)
    {
        if (cell.Count > 0)
        {
            var done = Loc.Stats["{0} complete(s)", cell.Count];
            var doneTitle = cell.Due ? done : Loc.Stats["{0}, not due", done];
            return TitleWithTodayPrefix(cell.Date, Loc.Stats["{0}: {1}", DateFormatService.Format(cell.Date), doneTitle]);
        }

        var status = cell.Due ? Loc.Stats["due, not done"] : Loc.Common["not due"];
        return TitleWithTodayPrefix(cell.Date, Loc.Stats["{0}: {1}", DateFormatService.Format(cell.Date), status]);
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
            Loc.Stats["Focus time"],
            () => formatted,
            () => Loc.Stats["From focus timer sessions"]);
    }

    private KpiDescriptor CreatePeakKpi(ActivityDashboardDto data)
    {
        var busiestDay = data.BusiestDay.GetValueOrDefault();
        var hasPeak = data.BusiestDay.HasValue && data.MaxDayCount > 0;
        return new KpiDescriptor(
            "stats-kpi-card--peak",
            Icons.Material.Filled.TrendingUp,
            Loc.Stats["Busiest day"],
            () => hasPeak ? DateFormatService.Format(busiestDay) : "-",
            () => hasPeak ? FormatBusiestDayDetail(busiestDay, data.MaxDayCount) : Loc.Stats["No activity in range"]);
    }

    private KpiDescriptor CreateStreakKpi()
    {
        var hasStreak = _bestStreakDays > 0;
        var streakDays = _bestStreakDays;
        var streakTitle = _bestStreakTitle;

        return new KpiDescriptor(
            "stats-kpi-card--streak",
            Icons.Material.Filled.Whatshot,
            Loc.Stats["Longest streak"],
            () => hasStreak ? Loc.Stats["{0} days", streakDays] : "-",
            () => hasStreak ? streakTitle ?? "" : Loc.Stats["No active streaks yet"]);
    }
}
