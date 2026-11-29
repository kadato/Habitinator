using System.Globalization;

using App.Shared.RCL.Models;
using App.Shared.RCL.Services;

namespace App.Web.Services;

public sealed partial class AiAssistantService
{
    private static bool TryParseIsoDate(string? raw, out DateOnly date) =>
        DateOnly.TryParseExact(raw?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryParsePastDate(string? raw, DateOnly today, out DateOnly date)
    {
        if (string.Equals(raw?.Trim(), "yesterday", StringComparison.OrdinalIgnoreCase))
        {
            date = today.AddDays(-1);
            return true;
        }

        return TryParseIsoDate(raw, out date) && date < today;
    }

    private static bool EventTypeMatchesSection(ActivityEventType eventType, BoardSection section) =>
        eventType switch
        {
            ActivityEventType.HabitPlus or ActivityEventType.HabitMinus => section == BoardSection.Habit,
            ActivityEventType.DailyComplete or ActivityEventType.DailyUncomplete or ActivityEventType.DailySkip =>
                section == BoardSection.Daily,
            ActivityEventType.TodoComplete or ActivityEventType.TodoUncomplete => section == BoardSection.Todo,
            _ => false
        };

    private static string FormatActivityOverview(ActivityOverviewDto overview)
    {
        var dashboard = overview.Dashboard;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Activity overview ({dashboard.RangeStart:yyyy-MM-dd} to {dashboard.RangeEnd:yyyy-MM-dd})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Total events: {dashboard.TotalEvents}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Focus time: {dashboard.TotalFocusMinutes} minutes");
        if (dashboard.BusiestDay is { } busiest)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"- Busiest day: {busiest:yyyy-MM-dd} with {dashboard.MaxDayCount} events");
        }

        sb.AppendLine();
        sb.AppendLine("## Dailies");
        if (overview.DailyContributions.Graphs.Count == 0)
        {
            sb.AppendLine("- No dailies tracked yet.");
        }
        else
        {
            foreach (var graph in overview.DailyContributions.Graphs.Take(20))
            {
                var checks = graph.Heatmap.Where(cell => cell.InDataRange).Sum(cell => cell.Count);
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- {graph.Title}: {checks} checks, {graph.CurrentStreak} day current streak, {graph.LongestStreak} day best, {graph.FocusMinutes} focus min [ID: {graph.BoardItemId}]");
            }
            if (overview.DailyContributions.Graphs.Count > 20)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- ...and {overview.DailyContributions.Graphs.Count - 20} more dailies.");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Habits");
        if (overview.HabitContributions.Graphs.Count == 0)
        {
            sb.AppendLine("- No habits tracked yet.");
        }
        else
        {
            foreach (var graph in overview.HabitContributions.Graphs.Take(20))
            {
                var target = graph.TargetCount is { } count ? $", target {count}" : string.Empty;
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- {graph.Title}: active {graph.ActiveDayCount}/{graph.PeriodDayCount} days{target}, {graph.FocusMinutes} focus min [ID: {graph.BoardItemId}]");
            }
            if (overview.HabitContributions.Graphs.Count > 20)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- ...and {overview.HabitContributions.Graphs.Count - 20} more habits.");
            }
        }

        return sb.ToString();
    }

    private static string FormatActivityEvents(
        IReadOnlyList<ActivityDayEventDto> events,
        DateOnly startDate,
        DateOnly endDate)
    {
        if (events.Count == 0)
        {
            return $"No activity events between {startDate:yyyy-MM-dd} and {endDate:yyyy-MM-dd}.";
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Activity events ({startDate:yyyy-MM-dd} to {endDate:yyyy-MM-dd})");
        sb.AppendLine("Newest first.");
        foreach (var item in events)
        {
            var title = string.IsNullOrWhiteSpace(item.BoardItemTitle) ? string.Empty : $" · {item.BoardItemTitle}";
            var label = string.IsNullOrWhiteSpace(item.CustomLabel) ? string.Empty : $" · {item.CustomLabel}";
            var duration = item.DurationSeconds is { } seconds
                ? string.Create(CultureInfo.InvariantCulture, $" · {seconds / 60} min")
                : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"- {item.OccurredAtUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC · {item.EventType}{title}{label}{duration}");
        }

        return sb.ToString();
    }
}
