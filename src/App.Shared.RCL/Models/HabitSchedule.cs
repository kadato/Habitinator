namespace App.Shared.RCL.Models;

/// <summary>
///     Weekday schedule for a habit. A zero mask means every day, so habits written
///     before schedules existed keep their old behavior. A non-zero mask uses the same
///     bits as <see cref="DailyWeekdays" />, and a full mask is normalized back to zero
///     because both describe the same schedule.
/// </summary>
public static class HabitSchedule
{
    public const int EveryDay = 0;

    public static IReadOnlyList<DayOfWeek> AllDays { get; } =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday,
    ];

    public static int Normalize(int weekdays)
    {
        var mask = DailyWeekdays.Normalize(weekdays);
        return mask == DailyWeekdays.All ? EveryDay : mask;
    }

    public static int Normalize(int? weekdays) => weekdays is { } value ? Normalize(value) : EveryDay;

    public static bool HasSchedule(int weekdays) => Normalize(weekdays) != EveryDay;

    public static bool IsScheduledOn(int weekdays, DayOfWeek day)
    {
        var mask = Normalize(weekdays);
        return mask == EveryDay || DailyWeekdays.Has(mask, day);
    }

    public static bool IsScheduledOn(int weekdays, DateOnly day) => IsScheduledOn(weekdays, day.DayOfWeek);

    /// <summary>
    ///     A habit is due on a scheduled day until its goal for the current reset period is met.
    ///     A habit without a goal stays due on every scheduled day.
    /// </summary>
    public static bool IsDueOnDate(HabitItem habit, DateOnly on)
    {
        ArgumentNullException.ThrowIfNull(habit);
        return IsScheduledOn(habit.HabitWeekdays, on) && !HabitGoal.IsMet(habit);
    }

    /// <summary>True when the habit has at least one due day inside the next seven days.</summary>
    public static bool IsScheduledWithinWeek(int weekdays, DateOnly from)
    {
        var mask = Normalize(weekdays);
        if (mask == EveryDay)
        {
            return true;
        }

        for (var offset = 0; offset < 7; offset++)
        {
            if (DailyWeekdays.Has(mask, from.AddDays(offset).DayOfWeek))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Long label such as "Mon, Wed, Fri", or "Every day" when there is no mask.</summary>
    public static string Label(int weekdays)
    {
        var mask = Normalize(weekdays);
        if (mask == EveryDay)
        {
            return "Every day";
        }

        return string.Join(", ", OrderedDays(mask).Select(ShortName));
    }

    public static IReadOnlyList<DayOfWeek> OrderedDays(int weekdays)
    {
        var mask = Normalize(weekdays);
        return mask == EveryDay
            ? AllDays
            : [.. AllDays.Where(day => DailyWeekdays.Has(mask, day))];
    }

    public static string ShortName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Mon",
        DayOfWeek.Tuesday => "Tue",
        DayOfWeek.Wednesday => "Wed",
        DayOfWeek.Thursday => "Thu",
        DayOfWeek.Friday => "Fri",
        DayOfWeek.Saturday => "Sat",
        DayOfWeek.Sunday => "Sun",
        _ => day.ToString(),
    };
}
