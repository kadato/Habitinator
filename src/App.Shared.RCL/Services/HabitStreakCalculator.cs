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
        if (startPeriod < oldestPeriod)
        {
            startPeriod = oldestPeriod;
        }

        if (startPeriod > currentPeriod)
        {
            return new HabitStreakDetails(0, 0, 0, 0, 0);
        }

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

        var runs = new List<int>();
        var periodsMet = 0;
        var periodsElapsed = 0;
        var run = 0;
        var currentPeriodMet = false;
        var lastScheduledPeriodMet = false;
        var todayIsScheduled = IsScheduledPeriod(currentPeriod, period, mask);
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

        // The open period may still be completed, so it does not break the streak yet.
        // Only the immediately previous scheduled period gets that grace: a gap of two
        // periods ended the streak. When today is not scheduled, the last scheduled
        // period is already closed, so a miss there ends the run immediately.
        var previousPeriodMet = false;
        if (todayIsScheduled && currentPeriod > startPeriod)
        {
            var previousScheduled = PreviousScheduledPeriod(currentPeriod, startPeriod, period, mask);
            previousPeriodMet = previousScheduled is { } p && totals.GetValueOrDefault(p) >= target;
        }

        var current = 0;
        if (runs.Count > 0)
        {
            if (todayIsScheduled)
            {
                if (currentPeriodMet || previousPeriodMet)
                {
                    current = runs[^1];
                }
            }
            else if (lastScheduledPeriodMet)
            {
                current = runs[^1];
            }
        }

        var previous = 0;
        if (runs.Count > 0)
        {
            if (current > 0)
            {
                if (runs.Count >= 2)
                {
                    previous = runs[^2];
                }
            }
            else
            {
                previous = runs[^1];
            }
        }

        var longest = runs.Count == 0 ? 0 : runs.Max();

        return new HabitStreakDetails(current, previous, longest, periodsMet, periodsElapsed);
    }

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
