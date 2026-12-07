namespace App.Shared.RCL.Models;

/// <summary>
///     Next-occurrence rules for a recurring to-do. A to-do has one open occurrence at a time:
///     completing it records the completion day and leaves it completed until the next occurrence
///     is due, then <see cref="BoardItemMapper.WithLocalDay(TodoItem, DateOnly)" /> reopens it.
/// </summary>
public static class TodoRepeatSchedule
{
    public const int MaxInterval = 999;

    /// <summary>Anchor days outside the 1 to 31 range are ignored, so a corrupt row falls back to the due date.</summary>
    public const int MinAnchorDay = 1;
    public const int MaxAnchorDay = 31;

    public static TodoRepeatType Normalize(TodoRepeatType repeat) =>
        Enum.IsDefined(repeat) ? repeat : TodoRepeatType.None;

    public static int NormalizeInterval(int interval) =>
        interval < 1 ? 1 : Math.Min(MaxInterval, interval);

    /// <summary>A repeat needs a due date, because the due date anchors the series.</summary>
    public static TodoRepeatType EffectiveRepeat(TodoRepeatType repeat, DateOnly? dueDate) =>
        dueDate is null ? TodoRepeatType.None : Normalize(repeat);

    /// <summary>The anchor day a monthly or yearly series keeps when a shorter month clamps it.</summary>
    public static int? NormalizeAnchorDay(int? anchorDay) =>
        anchorDay is >= MinAnchorDay and <= MaxAnchorDay ? anchorDay : null;

    /// <summary>
    ///     The anchor day to store when the user sets a repeat or moves its due date. A repeat
    ///     without a due date, or no repeat, has no anchor.
    /// </summary>
    public static int? AnchorDayFor(TodoRepeatType repeat, DateOnly? dueDate) =>
        Normalize(repeat) == TodoRepeatType.None || dueDate is not { } due ? null : due.Day;

    /// <summary>
    ///     The day of the month the series targets. A stored anchor wins, so Jan 31 still lands on
    ///     Mar 31 after February clamped it to Feb 28. Without an anchor, the due date's day is
    ///     used, which keeps rows written before the anchor existed working as before.
    /// </summary>
    public static int? EffectiveAnchorDay(TodoRepeatType repeat, DateOnly? dueDate, int? anchorDay)
    {
        if (Normalize(repeat) == TodoRepeatType.None || dueDate is null)
        {
            return null;
        }

        return NormalizeAnchorDay(anchorDay) ?? dueDate.Value.Day;
    }

    public static bool HasRepeat(TodoItem item) =>
        item.TodoRepeat != TodoRepeatType.None && item.TodoDueDate is not null;

    /// <summary>
    ///     First occurrence strictly after the occurrence that was completed. The current due date
    ///     anchors the series. A late completion skips the occurrences that already passed, so the
    ///     next one is always later than both the due date and the completion day. A monthly or
    ///     yearly series keeps its anchor day, using the last day of a shorter month.
    /// </summary>
    public static DateOnly? NextOccurrence(
        DateOnly? dueDate,
        TodoRepeatType repeat,
        int interval,
        DateOnly? lastCompletedOn,
        DateOnly? endDate,
        int? anchorDay = null)
    {
        var rule = Normalize(repeat);
        if (dueDate is not { } start || rule == TodoRepeatType.None)
        {
            return null;
        }

        var step = NormalizeInterval(interval);
        var reference = lastCompletedOn is { } last && last > start ? last : start;
        var next = Advance(start, rule, step, reference, NormalizeAnchorDay(anchorDay));
        if (next is not { } value)
        {
            return null;
        }

        return endDate is { } end && value > end ? null : value;
    }

    /// <summary>
    ///     The due date a completed repeating to-do reopens on, or null when it is not due yet.
    ///     Callers persist the change before the next toggle so the series advances once.
    /// </summary>
    public static DateOnly? RollForwardDueDate( // NOSONAR: public API with positional callers. A parameter object would break them.
        bool isCompleted,
        DateOnly? dueDate,
        TodoRepeatType repeat,
        int interval,
        DateOnly? lastCompletedOn,
        DateOnly? endDate,
        DateOnly today,
        int? anchorDay = null)
    {
        if (!isCompleted || lastCompletedOn is null)
        {
            return null;
        }

        return NextOccurrence(dueDate, repeat, interval, lastCompletedOn, endDate, anchorDay) is { } next && next <= today
            ? next
            : null;
    }

    /// <summary>
    ///     The first occurrence of a repeating to-do on or after <paramref name="from" />, or null
    ///     when the to-do does not repeat, has no due date, or the series has ended. An open to-do
    ///     starts at its due date; a completed one starts at its next occurrence. This forecasts
    ///     the series, so callers can project future occurrences without opening each one.
    /// </summary>
    public static DateOnly? FirstOccurrenceOnOrAfter(TodoItem todo, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(todo);
        if (todo.TodoDueDate is not { } due || Normalize(todo.TodoRepeat) == TodoRepeatType.None)
        {
            return null;
        }

        var start = todo.IsCompleted
            ? NextOccurrence(
                todo.TodoDueDate,
                todo.TodoRepeat,
                todo.TodoRepeatInterval,
                todo.TodoLastCompletedOn,
                todo.TodoRepeatEndDate,
                todo.TodoRepeatAnchorDay)
            : due;
        if (start is not { } current)
        {
            return null;
        }

        if (current >= from)
        {
            return current;
        }

        // NextOccurrence is strictly after its reference, so ask from the day before the window.
        var reference = from == DateOnly.MinValue ? from : from.AddDays(-1);
        return NextOccurrence(
            current,
            todo.TodoRepeat,
            todo.TodoRepeatInterval,
            reference,
            todo.TodoRepeatEndDate,
            todo.TodoRepeatAnchorDay);
    }

    /// <summary>Short label for the repeat badge, such as "Every 2 weeks".</summary>
    public static string Label(TodoRepeatType repeat, int interval)
    {
        var step = NormalizeInterval(interval);
        return Normalize(repeat) switch
        {
            TodoRepeatType.Daily => step == 1 ? Loc.Common["Daily"] : Loc.Common["Every {0} days", step],
            TodoRepeatType.Weekly => step == 1 ? Loc.Common["Weekly"] : Loc.Common["Every {0} weeks", step],
            TodoRepeatType.Monthly => step == 1 ? Loc.Common["Monthly"] : Loc.Common["Every {0} months", step],
            TodoRepeatType.Yearly => step == 1 ? Loc.Common["Yearly"] : Loc.Common["Every {0} years", step],
            _ => string.Empty
        };
    }

    /// <summary>Unit shown next to the interval field, matched to the repeat type and count.</summary>
    public static string UnitLabel(TodoRepeatType repeat, int interval)
    {
        var single = NormalizeInterval(interval) == 1;
        return Normalize(repeat) switch
        {
            TodoRepeatType.Daily => single ? Loc.Common["day"] : Loc.Common["days"],
            TodoRepeatType.Weekly => single ? Loc.Common["week"] : Loc.Common["weeks"],
            TodoRepeatType.Monthly => single ? Loc.Common["month"] : Loc.Common["months"],
            TodoRepeatType.Yearly => single ? Loc.Common["year"] : Loc.Common["years"],
            _ => Loc.Common["days"]
        };
    }

    private static DateOnly? Advance(DateOnly start, TodoRepeatType repeat, int step, DateOnly reference, int? anchorDay)
    {
        try
        {
            switch (repeat)
            {
                case TodoRepeatType.Daily:
                    {
                        var periods = (reference.DayNumber - start.DayNumber) / step;
                        return start.AddDays(checked((periods + 1) * step));
                    }
                case TodoRepeatType.Weekly:
                    {
                        var period = checked(step * 7);
                        var periods = (reference.DayNumber - start.DayNumber) / period;
                        return start.AddDays(checked((periods + 1) * period));
                    }
                case TodoRepeatType.Monthly:
                    {
                        var periods = (MonthIndex(reference) - MonthIndex(start)) / step;
                        if (AddMonthsClamped(start, periods * step, anchorDay) > reference)
                        {
                            periods--;
                        }

                        return AddMonthsClamped(start, (periods + 1) * step, anchorDay);
                    }
                case TodoRepeatType.Yearly:
                    {
                        var periods = (reference.Year - start.Year) / step;
                        if (AddYearsClamped(start, periods * step, anchorDay) > reference)
                        {
                            periods--;
                        }

                        return AddYearsClamped(start, (periods + 1) * step, anchorDay);
                    }
                default:
                    return null;
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // The series ran past the last supported date.
            return null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static int MonthIndex(DateOnly date) => (date.Year * 12) + date.Month - 1;

    private static DateOnly AddMonthsClamped(DateOnly date, int months, int? anchorDay)
    {
        var target = new DateOnly(date.Year, date.Month, 1).AddMonths(months);
        return new DateOnly(
            target.Year,
            target.Month,
            Math.Min(anchorDay ?? date.Day, DateTime.DaysInMonth(target.Year, target.Month)));
    }

    private static DateOnly AddYearsClamped(DateOnly date, int years, int? anchorDay)
    {
        var year = checked(date.Year + years);
        if (year is < 1 or > 9999)
        {
            throw new ArgumentOutOfRangeException(nameof(years));
        }

        return new DateOnly(
            year,
            date.Month,
            Math.Min(anchorDay ?? date.Day, DateTime.DaysInMonth(year, date.Month)));
    }
}
