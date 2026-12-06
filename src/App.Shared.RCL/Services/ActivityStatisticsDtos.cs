using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

public sealed record ActivityWeekBarDto(int Index, DateOnly WeekStart, int EventCount, int FocusMinutes);

public sealed record ActivityHeatmapCellDto(
    int DayRow,
    int WeekCol,
    DateOnly Date,
    int Count,
    int Intensity,
    bool InDataRange,
    bool Due = false);

public static class DailyGraphPeriods
{
    public const string Rolling370Days = "r370";
    public const string YearPrefix = "y";

    public static string ForCalendarYear(int year)
    {
        return $"{YearPrefix}{year}";
    }
}

/// <summary>GitHub-style contribution grid for one daily in the selected period.</summary>
public sealed record DailyContributionGraphDto(
    Guid BoardItemId,
    string Title,
    IReadOnlyList<ActivityHeatmapCellDto> Heatmap,
    int GridWeekColumns,
    int MaxDayCountInRange,
    IReadOnlyList<string> AvailablePeriodKeys,
    int CurrentStreak = 0,
    int LongestStreak = 0,
    int PreviousStreak = 0,
    int FocusMinutes = 0);

public sealed record DailyGraphPeriodOption(string Key, string Label);

public sealed record DailyItemStatsDto(
    Guid Id,
    string Title,
    DateOnly? DailyStartDate,
    DateOnly CreatedAt,
    DailyRepeatType DailyRepeat = DailyRepeatType.Daily,
    int DailyRepeatInterval = 1,
    int DailyWeekdays = 0,
    DateOnly? DailyLastCompletedOn = null);

public sealed record HabitItemStatsDto(
    Guid Id,
    string Title,
    DateOnly CreatedAt,
    int? TargetCount = null,
    HabitResetPeriod ResetPeriod = HabitResetPeriod.Daily,
    int Weekdays = 0);

public sealed record DailyContributionsViewDto(
    string PeriodKey,
    IReadOnlyList<DailyGraphPeriodOption> PeriodOptions,
    IReadOnlyList<DailyContributionGraphDto> Graphs,
    DateOnly RangeStart,
    DateOnly RangeEnd);

/// <summary>Heatmap, streaks, and active-day ratio for one habit in the selected period.</summary>
public sealed record HabitContributionGraphDto(
    Guid BoardItemId,
    string Title,
    IReadOnlyList<ActivityHeatmapCellDto> Heatmap,
    int GridWeekColumns,
    int ActiveDayCount,
    int PeriodDayCount,
    int MaxDayCountInRange,
    int? TargetCount = null,
    HabitResetPeriod ResetPeriod = HabitResetPeriod.Daily,
    int FocusMinutes = 0,
    int CurrentStreak = 0,
    int PreviousStreak = 0,
    int LongestStreak = 0,
    int PeriodsMet = 0,
    int PeriodsElapsed = 0,
    IReadOnlyList<string>? AvailablePeriodKeys = null,
    int Weekdays = 0);

public sealed record HabitContributionsViewDto(
    string PeriodKey,
    IReadOnlyList<DailyGraphPeriodOption> PeriodOptions,
    IReadOnlyList<HabitContributionGraphDto> Graphs,
    DateOnly RangeStart,
    DateOnly RangeEnd);

public sealed record ActivityDayEventDto(
    DateTimeOffset OccurredAtUtc,
    ActivityEventType EventType,
    string Label,
    string? BoardItemTitle,
    int? DurationSeconds,
    string? CustomLabel = null);

public sealed record ActivityDayDetailDto(
    DateOnly Date,
    IReadOnlyList<ActivityDayEventDto> Events,
    int FocusMinutesTotal);

public sealed record ActivityDashboardDto(
    string PeriodKey,
    IReadOnlyList<ActivityWeekBarDto> WeekBars,
    IReadOnlyList<ActivityHeatmapCellDto> Heatmap,
    int GridWeekColumns,
    int TotalEvents,
    int TotalFocusMinutes,
    int MaxDayCount,
    DateOnly? BusiestDay,
    DateOnly RangeStart,
    DateOnly RangeEnd,
    int HeatmapDataDayCount,
    DateOnly WeekBarsRangeStart,
    DateOnly WeekBarsRangeEnd,
    IReadOnlyList<string> AvailableTags);

public sealed record ActivityOverviewDto(
    ActivityDashboardDto Dashboard,
    DailyContributionsViewDto DailyContributions,
    HabitContributionsViewDto HabitContributions);

/// <summary>Cursor over a user's activity log. Clients compare it to decide whether cached views are stale.</summary>
public sealed record ActivityStatsCursorDto(
    string Cursor,
    int EventCount,
    DateTimeOffset? LastEventUtc);

/// <summary>
///     The part of the overview that ships in the prerendered page. The contribution grids
///     revalidate instead, because persisting them adds 550 KB to the page.
/// </summary>
public sealed record StatisticsDashboardState(
    ActivityDashboardDto Dashboard,
    IReadOnlyList<DailyGraphPeriodOption> PeriodOptions);
