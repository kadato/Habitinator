using System.Globalization;
using System.Text;

using App.Shared.RCL.Models;

namespace App.Shared.RCL.Services;

/// <summary>
///     Builds the title and body for the daily board reminder. Uses the same "today" calendar as
///     the board, see <see cref="DailySchedule" /> UTC, so dailies and to-dos match what the user sees in the app.
/// </summary>
public static class DailyReminderText
{
    public const string DefaultTitle = "Habitinator";

    /// <param name="todayUtc">Calendar day to evaluate, e.g. <see cref="DailySchedule.LocalToday" />.</param>
    public static (string Title, string Body) Build(BoardSnapshot snapshot, DateOnly todayUtc, int maxBodyLength = 1800)
    {
        return Build(snapshot, todayUtc, null, maxBodyLength);
    }

    /// <param name="todayUtc">Calendar day to evaluate, e.g. <see cref="DailySchedule.LocalToday" />.</param>
    public static (string Title, string Body) Build(
        BoardSnapshot snapshot,
        DateOnly todayUtc,
        string? dateFormat,
        int maxBodyLength = 1800)
    {
        var tomorrow = todayUtc.AddDays(1);
        var dueDailies = DueDailies(snapshot, todayUtc);
        List<string> dailies = [.. dueDailies
            .Select(d => d.Title)
            .OrderBy(t => t, StringComparer.Ordinal)];

        var deadlineTodos = DeadlineTodos(snapshot, todayUtc);

        List<string> tomorrowDailies = [.. snapshot.Dailies
            .Where(d => DailySchedule.IsScheduledOrPostponedOn(d, tomorrow))
            .Select(d => d.Title)
            .OrderBy(t => t, StringComparer.Ordinal)];
        List<TodoItem> tomorrowTodos = [.. snapshot.Todos
            .Where(t => !t.IsCompleted && t.TodoDueDate == tomorrow)
            .OrderBy(t => t.Title, StringComparer.Ordinal)];

        if (dailies.Count == 0 && deadlineTodos.Count == 0 && tomorrowDailies.Count == 0 && tomorrowTodos.Count == 0)
        {
            return (DefaultTitle, Loc.System["Nothing due today."]);
        }

        StringBuilder sb = new(256);
        if (dailies.Count > 0)
        {
            sb.Append(Loc.System["Dailies due: "]);
            sb.Append(string.Join(", ", dailies));
        }

        if (deadlineTodos.Count > 0)
        {
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            AppendDeadlineTodos(sb, deadlineTodos, todayUtc, dateFormat);
        }

        var tomorrowTotal = tomorrowDailies.Count + tomorrowTodos.Count;
        if (tomorrowTotal > 0)
        {
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            List<string> parts = [];
            if (tomorrowDailies.Count > 0)
            {
                parts.Add(Count(tomorrowDailies.Count, Loc.System["{0} daily"], Loc.System["{0} dailies"]));
            }

            if (tomorrowTodos.Count > 0)
            {
                parts.Add(Count(tomorrowTodos.Count, Loc.System["{0} to-do"], Loc.System["{0} to-dos"]));
            }

            sb.Append(Loc.System["Tomorrow: "]);
            sb.Append(string.Join(", ", parts));
            sb.Append('.');
        }

        var body = sb.ToString();
        if (maxBodyLength > 0 && body.Length > maxBodyLength)
        {
            body = body[..(maxBodyLength - 1)] + "…";
        }

        return (DefaultTitle, body);
    }

    /// <summary>
    ///     Builds the same text as <see cref="Build" /> and, when the reminder names exactly one
    ///     open daily, an action target for the Done and Skip buttons.
    /// </summary>
    public static DailyReminderPlan BuildPlan(
        BoardSnapshot snapshot,
        DateOnly todayUtc,
        string? dateFormat = null,
        int maxBodyLength = 1800)
    {
        var (title, body) = Build(snapshot, todayUtc, dateFormat, maxBodyLength);
        var dueDailies = DueDailies(snapshot, todayUtc);
        if (dueDailies.Count != 1)
        {
            return new DailyReminderPlan(title, body, null);
        }

        return new DailyReminderPlan(
            title,
            body,
            new DailyReminderActionPayload(dueDailies[0].Id, todayUtc));
    }

    /// <summary>
    ///     Builds the day's notifications. A day with one due daily keeps the Done and Skip buttons
    ///     on the digest. A day with several due dailies gives each daily its own notification, and
    ///     the digest stays as the summary, so no button has to choose between dailies.
    /// </summary>
    public static DailyReminderPlanSet BuildPlanSet(
        BoardSnapshot snapshot,
        DateOnly todayUtc,
        string? dateFormat = null,
        int maxBodyLength = 1800)
    {
        var digest = BuildPlan(snapshot, todayUtc, dateFormat, maxBodyLength);
        var dueDailies = DueDailies(snapshot, todayUtc);
        if (dueDailies.Count <= 1)
        {
            return new DailyReminderPlanSet(digest, []);
        }

        List<DailyReminderActionPlan> actions = [.. dueDailies
            .OrderBy(d => d.Title, StringComparer.Ordinal)
            .Select(d => new DailyReminderActionPlan(
                d.Title,
                string.Empty,
                new DailyReminderActionPayload(d.Id, todayUtc)))];

        return new DailyReminderPlanSet(digest, actions);
    }

    private static List<DailyItem> DueDailies(BoardSnapshot snapshot, DateOnly todayUtc) =>
        [.. snapshot.Dailies.Where(d => DailySchedule.IsDueOnDate(d, todayUtc))];

    private static string Count(int count, string singular, string plural) =>
        string.Format(
            CultureInfo.CurrentCulture,
            count == 1 ? singular : plural,
            count);

    private static List<TodoItem> DeadlineTodos(BoardSnapshot snapshot, DateOnly todayUtc) =>
        [.. snapshot.Todos
            .Where(t => !t.IsCompleted && t.TodoDueDate is { } due && due <= todayUtc)
            .OrderBy(t => t.TodoDueDate)
            .ThenBy(t => t.Title, StringComparer.Ordinal)];

    private static void AppendDeadlineTodos(
        StringBuilder sb,
        List<TodoItem> deadlineTodos,
        DateOnly todayUtc,
        string? dateFormat)
    {
        sb.Append(Loc.System["To-dos: "]);
        for (var i = 0; i < deadlineTodos.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            var t = deadlineTodos[i];
            var due = t.TodoDueDate ?? todayUtc;
            var suffix = due < todayUtc
                ? Loc.System[" (overdue)"]
                : string.Empty;
            sb.Append(t.Title);
            if (due != todayUtc)
            {
                sb.Append(" - ");
                sb.Append(FormatDate(due, dateFormat));
            }

            sb.Append(suffix);
        }
    }

    private static string FormatDate(DateOnly date, string? dateFormat)
    {
        var format = string.IsNullOrWhiteSpace(dateFormat) ? UserPreferences.DefaultDateFormat : dateFormat;
        return date.ToString(format, CultureInfo.InvariantCulture);
    }
}
