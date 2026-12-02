using App.Shared.RCL.Services;

namespace App.Shared.RCL.Models;

/// <summary>One-tap board filters for due now, overdue, this week, and high priority.</summary>
public enum BoardQuickFilter
{
    All,
    DueNow,
    Overdue,
    ThisWeek,
    HighPriority
}

public static class BoardQuickFilterRules
{
    public static bool Matches(
        BoardSection section,
        BoardItem item,
        BoardQuickFilter filter,
        DateOnly today,
        IUserTimeZoneService? timeZone = null)
    {
        if (filter == BoardQuickFilter.All)
        {
            return true;
        }

        // Priority applies to every section, so it does not need a per-section rule.
        if (filter == BoardQuickFilter.HighPriority)
        {
            return BoardPriorityRules.IsHigh(item.Priority);
        }

        return section switch
        {
            BoardSection.Habit => item is HabitItem habit && MatchesHabit(habit, filter, today),
            BoardSection.Daily => item is DailyItem daily && MatchesDaily(daily, filter, today, timeZone),
            BoardSection.Todo => item is TodoItem todo && MatchesTodo(todo, filter, today),
            _ => true
        };
    }

    private static bool MatchesHabit(HabitItem item, BoardQuickFilter filter, DateOnly today) =>
        filter switch
        {
            BoardQuickFilter.DueNow => HabitSchedule.IsDueOnDate(item, today),
            BoardQuickFilter.Overdue => false,
            BoardQuickFilter.ThisWeek => HabitSchedule.IsScheduledWithinWeek(item.HabitWeekdays, today),
            _ => true
        };

    private static bool MatchesDaily(
        DailyItem item,
        BoardQuickFilter filter,
        DateOnly today,
        IUserTimeZoneService? timeZone)
    {
        var overdue = DailyRollover.GetOldestMiss(item, today, timeZone) is not null;
        return filter switch
        {
            BoardQuickFilter.DueNow => !item.IsCompleted && (overdue || DailySchedule.IsDueOnDate(item, today)),
            BoardQuickFilter.Overdue => overdue,
            BoardQuickFilter.ThisWeek => IsScheduledWithinWeek(item, today),
            _ => true
        };
    }

    private static bool MatchesTodo(TodoItem item, BoardQuickFilter filter, DateOnly today) =>
        filter switch
        {
            BoardQuickFilter.DueNow => !item.IsCompleted && item.TodoDueDate is { } due && due <= today,
            BoardQuickFilter.Overdue => !item.IsCompleted && item.TodoDueDate is { } due && due < today,
            BoardQuickFilter.ThisWeek => item.TodoDueDate is { } due
                && due >= today
                && due <= today.AddDays(6),
            _ => true
        };

    private static bool IsScheduledWithinWeek(DailyItem item, DateOnly today)
    {
        for (var offset = 0; offset < 7; offset++)
        {
            if (DailySchedule.IsScheduledOrPostponedOn(item, today.AddDays(offset)))
            {
                return true;
            }
        }

        return false;
    }
}
