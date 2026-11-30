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
            _ => item
        };
    }

    public static DailyItem WithLocalDay(DailyItem daily, DateOnly today) => daily with
    {
        IsCompleted = DailySchedule.IsCompletedForToday(daily.DailyLastCompletedOn, daily.IsCompleted, today),
        ChecklistJson = DailyChecklistJson.ResetDoneForCycle(daily.ChecklistJson, daily, today),
    };

    public static HabitItem WithLocalDay(HabitItem habit, DateOnly today) => ApplyHabitDay(habit, today);

    /// <summary>To-dos do not change at the day boundary. Kept for symmetric call sites.</summary>
    public static TodoItem WithLocalDay(TodoItem todo, DateOnly today) => todo;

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
