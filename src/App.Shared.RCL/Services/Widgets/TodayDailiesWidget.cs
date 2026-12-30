using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services.Widgets;

/// <summary>
///     The dailies saved for the home-screen widget. The widget has no board service, so the app
///     writes this file whenever the board changes, and the widget derives the rows for whatever
///     day it renders. Schedule fields are enough, because completion, skipping, and postponing
///     are all expressed as dates.
/// </summary>
public sealed record TodayDailiesWidgetSnapshot(
    bool IsSignedIn,
    IReadOnlyList<DailyItem> Dailies,
    DateTimeOffset? UpdatedAtUtc = null,
    DateTimeOffset? ExpiresAtUtc = null)
{
    public const string FileName = "today-dailies-widget.json";
}

/// <summary>One daily row in the widget.</summary>
public sealed record TodayDailiesWidgetRow(Guid Id, string Title, bool IsDone, bool IsSkipped);

/// <summary>The widget's content for one day.</summary>
public sealed record TodayDailiesWidgetContent(
    bool IsSignedIn,
    IReadOnlyList<TodayDailiesWidgetRow> Rows,
    int DueCount,
    int DoneCount,
    int TotalCount)
{
    /// <summary>True when the widget hides dailies past its row limit.</summary>
    public bool HasMore => TotalCount > Rows.Count;
}

/// <summary>Builds the widget's rows for a day from the saved dailies.</summary>
public static class TodayDailiesWidget
{
    /// <summary>Rows the widget shows before it collapses the rest into a count.</summary>
    public const int MaxRows = 6;

    public static TodayDailiesWidgetContent Build(
        TodayDailiesWidgetSnapshot snapshot,
        DateOnly today,
        int maxRows = MaxRows)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var limit = Math.Max(1, maxRows);

        List<(DailyItem Daily, bool IsDone, bool IsSkipped)> scheduled = [];
        foreach (var daily in snapshot.Dailies)
        {
            if (!DailySchedule.IsScheduledOrPostponedOn(daily, today))
            {
                continue;
            }

            var isDone = DailySchedule.IsCompletedForToday(daily.DailyLastCompletedOn, daily.IsCompleted, today);
            var isSkipped = !isDone && DailySchedule.IsSkippedOn(daily, today);
            scheduled.Add((daily, isDone, isSkipped));
        }

        // Pending first, then done, then skipped. OrderBy is stable, so the board order
        // survives inside each group.
        var ordered = scheduled
            .OrderBy(entry => Rank(entry.IsDone, entry.IsSkipped))
            .ToList();

        var rows = new List<TodayDailiesWidgetRow>(Math.Min(limit, ordered.Count));
        foreach (var entry in ordered.Take(limit))
        {
            rows.Add(new TodayDailiesWidgetRow(entry.Daily.Id, entry.Daily.Title, entry.IsDone, entry.IsSkipped));
        }

        return new TodayDailiesWidgetContent(
            snapshot.IsSignedIn,
            rows,
            DueCount: ordered.Count(entry => !entry.IsDone && !entry.IsSkipped),
            DoneCount: ordered.Count(entry => entry.IsDone),
            TotalCount: ordered.Count);
    }

    private static int Rank(bool isDone, bool isSkipped)
    {
        if (isDone)
        {
            return 1;
        }

        return isSkipped ? 2 : 0;
    }
}
