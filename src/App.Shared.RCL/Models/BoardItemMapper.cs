namespace App.Shared.RCL.Models;

/// <summary>
/// The single place that applies the user's local day to a board item.
/// Every host maps stored rows to models through this method, so daily completion,
/// checklist resets, and habit counter resets agree across server snapshots, sync
/// deltas, data export, and the offline mirror. Callers copy stored fields first,
/// including any computed daily streak as <see cref="DailyItem.Counter" />, then pass
/// the result to <see cref="WithLocalDay" />.
/// </summary>
public static class BoardItemMapper
{
    public static BoardItem WithLocalDay(BoardItem item, DateOnly today)
    {
        return item switch
        {
            DailyItem daily => WithLocalDay(daily, today),
            HabitItem habit => WithLocalDay(habit, today),
            TodoItem todo => WithLocalDay(todo, today),
            _ => item
        };
    }

    public static DailyItem WithLocalDay(DailyItem daily, DateOnly today) => daily with
    {
        IsCompleted = DailySchedule.IsCompletedForToday(daily.DailyLastCompletedOn, daily.IsCompleted, today),
        ChecklistJson = DailyChecklistJson.ResetDoneForCycle(daily.ChecklistJson, daily, today),
    };

    public static HabitItem WithLocalDay(HabitItem habit, DateOnly today) => ApplyHabitDay(habit, today);

    /// <summary>
    ///     Reopens a completed repeating to-do on its next occurrence. The stored row keeps the old
    ///     due date and completion day until the next mutation, so every read must apply the same
    ///     rule. The toggle paths call <see cref="TodoRepeatSchedule.RollForwardDueDate" /> before
    ///     they flip the check, so the series cannot advance twice.
    /// </summary>
    public static TodoItem WithLocalDay(TodoItem todo, DateOnly today)
    {
        return TodoRepeatSchedule.RollForwardDueDate(
            todo.IsCompleted,
            todo.TodoDueDate,
            todo.TodoRepeat,
            todo.TodoRepeatInterval,
            todo.TodoLastCompletedOn,
            todo.TodoRepeatEndDate,
            today,
            todo.TodoRepeatAnchorDay) is { } due
            ? todo with
            {
                IsCompleted = false,
                TodoDueDate = due,
                TodoLastCompletedOn = null
            }
            : todo;
    }

    private static HabitItem ApplyHabitDay(HabitItem habit, DateOnly today)
    {
        var (counter, negative) = HabitResetSchedule.EffectiveCounters(
            habit.Counter, habit.NegativeCounter, habit.HabitPeriodStart, today, habit.ResetPeriod);
        return habit with
        {
            Counter = counter,
            NegativeCounter = negative,
            HabitPeriodStart = HabitResetSchedule.EffectiveAnchor(habit.HabitPeriodStart, today, habit.ResetPeriod),
        };
    }
}
