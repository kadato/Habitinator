using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>The current, previous, and longest habit streak, plus goal coverage.</summary>
public sealed record HabitStreakDetails(int Current, int Previous, int Longest, int PeriodsMet, int PeriodsElapsed);

/// <summary>
///     Consecutive habit periods that met the habit goal. A period is one local day, week, or month,
///     matching <see cref="HabitResetSchedule" />. A habit without a goal counts a period when it has at
///     least one positive log. Negative ticks and timer sessions do not count.
/// </summary>
/// <remarks>
///     The walk starts at the habit's creation period, or at the earliest supplied log when imported
///     history predates the row. It ends at the local period that contains <c>today</c>. Only the
///     supplied <c>plusCountsByDay</c> days can meet a period, so a caller that passes one range caps
///     the streak at that range, the same way <see cref="DailyStreakCalculator" /> does.
/// </remarks>
public static class HabitStreakCalculator
{
    public static HabitStreakDetails Compute(
        DateOnly createdOn,
        int? targetCount,
        HabitResetPeriod period,
        DateOnly today,
        IReadOnlyDictionary<DateOnly, int> plusCountsByDay,
        int weekdays = 0)
    {
        ArgumentNullException.ThrowIfNull(plusCountsByDay);

        var target = HabitGoal.Normalize(targetCount) ?? 1;
        var mask = HabitSchedule.Normalize(weekdays);
        var currentPeriod = HabitResetSchedule.PeriodStartFor(today, period);
        var startPeriod = ClampStartPeriod(createdOn, today, period, plusCountsByDay);

        if (startPeriod > currentPeriod)
        {
            return new HabitStreakDetails(0, 0, 0, 0, 0);
        }

        var totals = BuildPeriodTotals(plusCountsByDay, period, startPeriod, currentPeriod);
        var walk = WalkPeriods(startPeriod, currentPeriod, period, mask, target, totals);

        var todayIsScheduled = IsScheduledPeriod(currentPeriod, period, mask);
        var previousPeriodMet = IsPreviousPeriodMet(currentPeriod, startPeriod, period, mask, target, totals);

        var current = CurrentStreakLength(walk.Runs, todayIsScheduled, walk.CurrentPeriodMet, walk.LastScheduledPeriodMet, previousPeriodMet);
        var previous = PreviousStreakLength(walk.Runs, current);
        var longest = walk.Runs.Count == 0 ? 0 : walk.Runs.Max();

        return new HabitStreakDetails(current, previous, longest, walk.PeriodsMet, walk.PeriodsElapsed);
    }

    private static DateOnly ClampStartPeriod(
        DateOnly createdOn,
        DateOnly today,
        HabitResetPeriod period,
        IReadOnlyDictionary<DateOnly, int> plusCountsByDay)
    {
        var startPeriod = HabitResetSchedule.PeriodStartFor(createdOn, period);
        foreach (var day in plusCountsByDay.Keys)
        {
            var logPeriod = HabitResetSchedule.PeriodStartFor(day, period);
            if (logPeriod < startPeriod)
            {
                startPeriod = logPeriod;
            }
        }

        // A corrupt row from year 1 must not turn into a long walk.
        var oldestPeriod = HabitResetSchedule.PeriodStartFor(today.AddDays(-DailySchedule.MaxHistoryDays), period);
        return startPeriod < oldestPeriod ? oldestPeriod : startPeriod;
    }

    private static Dictionary<DateOnly, int> BuildPeriodTotals(
        IReadOnlyDictionary<DateOnly, int> plusCountsByDay,
        HabitResetPeriod period,
        DateOnly startPeriod,
        DateOnly currentPeriod)
    {
        var totals = new Dictionary<DateOnly, int>();
        foreach (var (day, count) in plusCountsByDay)
        {
            var logPeriod = HabitResetSchedule.PeriodStartFor(day, period);
            if (logPeriod < startPeriod || logPeriod > currentPeriod)
            {
                continue;
            }

            totals[logPeriod] = totals.GetValueOrDefault(logPeriod) + count;
        }

        return totals;
    }

    private static PeriodWalk WalkPeriods(
        DateOnly startPeriod,
        DateOnly currentPeriod,
        HabitResetPeriod period,
        int mask,
        int target,
        Dictionary<DateOnly, int> totals)
    {
        var runs = new List<int>();
        var periodsMet = 0;
        var periodsElapsed = 0;
        var run = 0;
        var currentPeriodMet = false;
        var lastScheduledPeriodMet = false;
        for (var p = startPeriod; p <= currentPeriod; p = Next(p, period))
        {
            if (!IsScheduledPeriod(p, period, mask))
            {
                continue;
            }

            periodsElapsed++;
            currentPeriodMet = totals.GetValueOrDefault(p) >= target;
            lastScheduledPeriodMet = currentPeriodMet;
            if (currentPeriodMet)
            {
                periodsMet++;
                run++;
            }
            else if (run > 0)
            {
                runs.Add(run);
                run = 0;
            }
        }

        if (run > 0)
        {
            runs.Add(run);
        }

        return new PeriodWalk(runs, periodsMet, periodsElapsed, currentPeriodMet, lastScheduledPeriodMet);
    }

    // The open period may still be completed, so it does not break the streak yet.
    // Only the immediately previous scheduled period gets that grace. A gap of two
    // periods ended the streak. When today is not scheduled, the last scheduled
    // period is already closed, so a miss there ends the run immediately.
    private static bool IsPreviousPeriodMet(
        DateOnly currentPeriod,
        DateOnly startPeriod,
        HabitResetPeriod period,
        int mask,
        int target,
        Dictionary<DateOnly, int> totals)
    {
        if (!IsScheduledPeriod(currentPeriod, period, mask) || currentPeriod <= startPeriod)
        {
            return false;
        }

        var previousScheduled = PreviousScheduledPeriod(currentPeriod, startPeriod, period, mask);
        return previousScheduled is { } p && totals.GetValueOrDefault(p) >= target;
    }

    private static int CurrentStreakLength(
        List<int> runs,
        bool todayIsScheduled,
        bool currentPeriodMet,
        bool lastScheduledPeriodMet,
        bool previousPeriodMet)
    {
        if (runs.Count == 0)
        {
            return 0;
        }

        if (todayIsScheduled)
        {
            return currentPeriodMet || previousPeriodMet ? runs[^1] : 0;
        }

        return lastScheduledPeriodMet ? runs[^1] : 0;
    }

    private static int PreviousStreakLength(List<int> runs, int current)
    {
        if (runs.Count == 0)
        {
            return 0;
        }

        if (current > 0)
        {
            return runs.Count >= 2 ? runs[^2] : 0;
        }

        return runs[^1];
    }

    private sealed record PeriodWalk(
        List<int> Runs,
        int PeriodsMet,
        int PeriodsElapsed,
        bool CurrentPeriodMet,
        bool LastScheduledPeriodMet);

    private static DateOnly Next(DateOnly periodStart, HabitResetPeriod period) => period switch
    {
        HabitResetPeriod.Weekly => periodStart.AddDays(7),
        HabitResetPeriod.Monthly => periodStart.AddMonths(1),
        _ => periodStart.AddDays(1)
    };

    private static DateOnly Previous(DateOnly periodStart, HabitResetPeriod period) => period switch
    {
        HabitResetPeriod.Weekly => periodStart.AddDays(-7),
        HabitResetPeriod.Monthly => periodStart.AddMonths(-1),
        _ => periodStart.AddDays(-1)
    };

    private static bool IsScheduledPeriod(DateOnly periodStart, HabitResetPeriod period, int weekdays) =>
        period != HabitResetPeriod.Daily || HabitSchedule.IsScheduledOn(weekdays, periodStart);

    private static DateOnly? PreviousScheduledPeriod(
        DateOnly currentPeriod,
        DateOnly startPeriod,
        HabitResetPeriod period,
        int weekdays)
    {
        var p = Previous(currentPeriod, period);
        while (p >= startPeriod && !IsScheduledPeriod(p, period, weekdays))
        {
            p = Previous(p, period);
        }

        return p >= startPeriod ? p : null;
    }
}
