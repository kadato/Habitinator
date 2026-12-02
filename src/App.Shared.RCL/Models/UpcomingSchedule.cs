namespace App.Shared.RCL.Models;

/// <summary>One calendar day in the upcoming view.</summary>
public sealed record UpcomingDay(
    DateOnly Date,
    bool IsToday,
    IReadOnlyList<DailyItem> Dailies,
    IReadOnlyList<TodoItem> TodosDue);

/// <summary>
/// Projects dailies and to-dos into calendar days using <see cref="DailySchedule" />.
/// Today shows only items still due, future days show everything scheduled.
/// </summary>
public static class UpcomingSchedule
{
    /// <summary>How many days the upcoming view covers, including today.</summary>
    public const int DefaultDaysAhead = 7;

    /// <summary>Hard cap on the projection window so a wide interval cannot spin.</summary>
    public const int MaxDaysAhead = 31;

    public static IReadOnlyList<UpcomingDay> GetUpcomingDays(
        BoardSnapshot snapshot,
        DateOnly today,
        int daysAhead = DefaultDaysAhead)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var count = Math.Max(1, Math.Min(MaxDaysAhead, daysAhead));
        List<UpcomingDay> days = [];
        for (var offset = 0; offset < count; offset++)
        {
            var date = today.AddDays(offset);
            var isToday = offset == 0;
            List<DailyItem> dailies = [.. snapshot.Dailies
                .Where(d => isToday ? DailySchedule.IsDueOnDate(d, date) : DailySchedule.IsScheduledOrPostponedOn(d, date))
                .OrderBy(d => d.Title, StringComparer.Ordinal)];
            List<TodoItem> todos = [.. snapshot.Todos
                .Where(t => TodoAppearsOn(t, date, today))
                .OrderBy(t => t.Title, StringComparer.Ordinal)];
            days.Add(new UpcomingDay(date, isToday, dailies, todos));
        }

        return days;
    }

    /// <summary>To-dos past their due date, oldest first.</summary>
    public static IReadOnlyList<TodoItem> GetOverdueTodos(BoardSnapshot snapshot, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. snapshot.Todos
            .Where(t => !t.IsCompleted && t.TodoDueDate is { } due && due < today)
            .OrderBy(t => t.TodoDueDate)
            .ThenBy(t => t.Title, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     True when the to-do is listed on <paramref name="date" />: an open one-off on its due
    ///     date, the open occurrence of a repeating to-do on its due date, or a forecast
    ///     occurrence of the series. A forecast starts after today for an overdue open occurrence,
    ///     because the overdue card already lists that occurrence.
    /// </summary>
    public static bool TodoAppearsOn(TodoItem todo, DateOnly date, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(todo);
        if (todo.TodoDueDate is not { } due)
        {
            return false;
        }

        if (todo.TodoRepeat == TodoRepeatType.None)
        {
            return !todo.IsCompleted && due == date;
        }

        if (!todo.IsCompleted && due == date)
        {
            return true;
        }

        if (date < today || (!todo.IsCompleted && due < today && date == today))
        {
            return false;
        }

        return TodoRepeatSchedule.FirstOccurrenceOnOrAfter(todo, date) == date;
    }

    /// <summary>True when <paramref name="date" /> is the occurrence the stored row represents.</summary>
    public static bool IsCurrentTodoOccurrence(TodoItem todo, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(todo);
        return !todo.IsCompleted && todo.TodoDueDate == date;
    }

    /// <summary>Short schedule reason shown under an upcoming daily, e.g. "Mon, Wed, Fri" or "Every 2 weeks".</summary>
    public static string DescribeDaily(DailyItem daily)
    {
        ArgumentNullException.ThrowIfNull(daily);
        var interval = Math.Max(1, Math.Min(999, daily.DailyRepeatInterval));
        var mask = DailyWeekdays.Normalize(daily.DailyWeekdays);
        return daily.DailyRepeat switch
        {
            DailyRepeatType.Daily => interval == 1 ? "Daily" : $"Every {interval} days",
            DailyRepeatType.Weekly when mask != DailyWeekdays.None => DescribeWeekdays(mask, interval),
            DailyRepeatType.Weekly => interval == 1 ? "Weekly" : $"Every {interval} weeks",
            DailyRepeatType.Monthly => interval == 1 ? "Monthly" : $"Every {interval} months",
            DailyRepeatType.Yearly => interval == 1 ? "Yearly" : $"Every {interval} years",
            _ => interval == 1 ? "Daily" : $"Every {interval} days",
        };
    }

    private static string DescribeWeekdays(int mask, int interval)
    {
        var names = DailyWeekdays.ToDays(mask).Select(ShortName);
        var days = string.Join(", ", names);
        return interval == 1 ? days : $"{days}, every {interval} weeks";
    }

    private static string ShortName(DayOfWeek day) => day switch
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
