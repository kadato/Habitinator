namespace App.Shared.RCL.Models;

/// <summary>Habit goal helpers shared by the board, editors, stats, and sync.</summary>
public static class HabitGoal
{
    public const int MaxTargetCount = 1_000_000;

    /// <summary>Null or zero means no goal. Negative values and values above the cap are clamped.</summary>
    public static int? Normalize(int? targetCount) =>
        targetCount is > 0 ? Math.Min(targetCount.Value, MaxTargetCount) : null;

    public static bool HasGoal(HabitItem item) => item.TargetCount is > 0;

    public static bool IsMet(HabitItem item) =>
        item.TargetCount is > 0 && item.Counter >= item.TargetCount.Value;

    public static int ProgressPercent(HabitItem item)
    {
        if (item.TargetCount is not > 0)
        {
            return 0;
        }

        return (int)Math.Clamp(100L * item.Counter / item.TargetCount.Value, 0, 100);
    }

    /// <summary>Short period word used in labels such as "4 of 8 today".</summary>
    public static string PeriodWord(HabitResetPeriod period) => period switch
    {
        HabitResetPeriod.Weekly => "this week",
        HabitResetPeriod.Monthly => "this month",
        _ => "today"
    };

    /// <summary>Compact unit used in stats labels, for example "8/day".</summary>
    public static string PeriodUnit(HabitResetPeriod period) => period switch
    {
        HabitResetPeriod.Weekly => "week",
        HabitResetPeriod.Monthly => "month",
        _ => "day"
    };

    /// <summary>Plural unit used in streak labels, for example "3 weeks".</summary>
    public static string PeriodUnitPlural(HabitResetPeriod period) => period switch
    {
        HabitResetPeriod.Weekly => "weeks",
        HabitResetPeriod.Monthly => "months",
        _ => "days"
    };

    /// <summary>Short goal badge for stats, for example "Goal 3/week". Null when there is no goal.</summary>
    public static string? Label(int? targetCount, HabitResetPeriod period) =>
        targetCount is > 0
            ? $"Goal {targetCount}/{PeriodUnit(period)}"
            : null;

    /// <summary>Long goal description for a tooltip. Empty when there is no goal.</summary>
    public static string Description(int? targetCount, HabitResetPeriod period) =>
        targetCount is > 0
            ? $"{targetCount} positive logs per {PeriodUnit(period)}"
            : string.Empty;
}
