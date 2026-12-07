using System.Globalization;
using System.Text;

namespace App.Shared.RCL.Models;

/// <summary>
///     Builds an iCalendar file from the open to-dos, the upcoming occurrences of recurring to-dos,
///     and the daily occurrences in a window. Dates are all-day entries in the user's local
///     calendar, so no time zone is attached.
/// </summary>
public static class CalendarExport
{
    /// <summary>Days covered by a default export, including today.</summary>
    public const int DefaultDaysAhead = 90;

    /// <summary>Hard cap on the daily window so a large request cannot produce an unbounded file.</summary>
    public const int MaxDaysAhead = 366;

    public static string Build(
        BoardSnapshot snapshot,
        DateOnly today,
        int daysAhead = DefaultDaysAhead,
        DateTimeOffset? generatedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var days = Math.Clamp(daysAhead, 1, MaxDaysAhead);
        var stamp = ToUtcStamp(generatedAtUtc ?? DateTimeOffset.UtcNow);

        List<CalendarEntry> entries = [];
        var lastDay = today.AddDays(days - 1);
        AddTodoEntries(entries, snapshot.Todos, today, lastDay, days);
        AddDailyEntries(entries, snapshot.Dailies, today, lastDay);
        entries.Sort(CompareEntries);
        return RenderCalendar(entries, stamp);
    }

    private static void AddTodoEntries(
        List<CalendarEntry> entries,
        IReadOnlyList<TodoItem> todos,
        DateOnly today,
        DateOnly lastDay,
        int days)
    {
        foreach (var todo in todos)
        {
            if (todo.TodoDueDate is not { } due)
            {
                continue;
            }

            if (todo.TodoRepeat == TodoRepeatType.None)
            {
                if (!todo.IsCompleted)
                {
                    entries.Add(TodoEntry(todo, due, legacyUid: true));
                }

                continue;
            }

            AddRepeatingTodoEntries(entries, todo, due, today, lastDay, days);
        }
    }

    private static void AddRepeatingTodoEntries(
        List<CalendarEntry> entries,
        TodoItem todo,
        DateOnly due,
        DateOnly today,
        DateOnly lastDay,
        int days)
    {
        // A completed occurrence is not shown. Its next occurrence and the ones after it are.
        var first = todo.IsCompleted
            ? TodoRepeatSchedule.NextOccurrence(
                todo.TodoDueDate,
                todo.TodoRepeat,
                todo.TodoRepeatInterval,
                todo.TodoLastCompletedOn,
                todo.TodoRepeatEndDate,
                todo.TodoRepeatAnchorDay)
            : due;
        if (first is { } current && current <= lastDay && (!todo.IsCompleted || current >= today))
        {
            entries.Add(TodoEntry(todo, current, legacyUid: !todo.IsCompleted));
        }

        // Walk the series from the first occurrence. An open overdue occurrence keeps its old
        // date, while the chain jumps to the first day from today and skips the missed dates.
        for (var i = 0; first is { } baseDate && baseDate <= lastDay && i <= days; i++)
        {
            var reference = baseDate >= today ? baseDate : today.AddDays(-1);
            var next = TodoRepeatSchedule.NextOccurrence(
                baseDate,
                todo.TodoRepeat,
                todo.TodoRepeatInterval,
                reference,
                todo.TodoRepeatEndDate,
                todo.TodoRepeatAnchorDay);
            if (next is not { } nextDate)
            {
                break;
            }

            if (nextDate >= today && nextDate <= lastDay)
            {
                entries.Add(TodoEntry(todo, nextDate, legacyUid: false));
            }

            first = nextDate;
        }
    }

    private static void AddDailyEntries(
        List<CalendarEntry> entries,
        IReadOnlyList<DailyItem> dailies,
        DateOnly today,
        DateOnly lastDay)
    {
        foreach (var daily in dailies)
        {
            for (var date = today; date <= lastDay; date = date.AddDays(1))
            {
                if (!DailySchedule.IsScheduledOrPostponedOn(daily, date)
                    || DailySchedule.IsSkippedOn(daily, date))
                {
                    continue;
                }

                entries.Add(new CalendarEntry(
                    date,
                    0,
                    $"daily-{daily.Id:N}-{date:yyyyMMdd}@habitinator",
                    "Daily",
                    daily.Title,
                    daily.Notes,
                    daily.Tags));
            }
        }
    }

    private static int CompareEntries(CalendarEntry left, CalendarEntry right)
    {
        var byDate = left.Date.CompareTo(right.Date);
        if (byDate != 0)
        {
            return byDate;
        }

        var bySection = left.SectionOrder.CompareTo(right.SectionOrder);
        if (bySection != 0)
        {
            return bySection;
        }

        var byTitle = string.Compare(left.Title, right.Title, StringComparison.Ordinal);
        return byTitle != 0 ? byTitle : string.CompareOrdinal(left.Uid, right.Uid);
    }

    private static string RenderCalendar(List<CalendarEntry> entries, string stamp)
    {
        var builder = new StringBuilder(512 + (entries.Count * 256));
        AppendLine(builder, "BEGIN:VCALENDAR");
        AppendLine(builder, "VERSION:2.0");
        AppendLine(builder, "PRODID:-//Habitinator//Calendar export//EN");
        AppendLine(builder, "CALSCALE:GREGORIAN");
        AppendLine(builder, "METHOD:PUBLISH");
        AppendLine(builder, "X-WR-CALNAME:Habitinator");
        AppendLine(builder, "X-WR-CALDESC:Upcoming dailies and dated to-dos from Habitinator.");

        foreach (var entry in entries)
        {
            AppendEntry(builder, entry, stamp);
        }

        AppendLine(builder, "END:VCALENDAR");
        return builder.ToString();
    }

    private static void AppendEntry(StringBuilder builder, CalendarEntry entry, string stamp)
    {
        AppendLine(builder, "BEGIN:VEVENT");
        AppendLine(builder, "UID:" + entry.Uid);
        AppendLine(builder, "DTSTAMP:" + stamp);
        AppendLine(builder, "DTSTART;VALUE=DATE:" + entry.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        AppendLine(builder, "DTEND;VALUE=DATE:" + entry.Date.AddDays(1).ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        AppendLine(builder, "SUMMARY:" + EscapeText(entry.Title));
        if (!string.IsNullOrWhiteSpace(entry.Notes))
        {
            AppendLine(builder, "DESCRIPTION:" + EscapeText(entry.Notes));
        }

        var categories = string.Join(",", BoardTagUtil.ParseTags(entry.Tags).Select(EscapeText));
        if (categories.Length > 0)
        {
            AppendLine(builder, "CATEGORIES:" + categories);
        }

        AppendLine(builder, "X-HABITINATOR-SECTION:" + entry.Section);
        AppendLine(builder, "TRANSP:TRANSPARENT");
        AppendLine(builder, "STATUS:CONFIRMED");
        AppendLine(builder, "END:VEVENT");
    }

    private static string ToUtcStamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    ///     One to-do occurrence. The current open occurrence keeps the legacy UID so an existing
    ///     calendar subscription does not duplicate it. Later occurrences carry their date.
    /// </summary>
    private static CalendarEntry TodoEntry(TodoItem todo, DateOnly date, bool legacyUid) =>
        new(
            date,
            1,
            legacyUid
                ? $"todo-{todo.Id:N}@habitinator"
                : $"todo-{todo.Id:N}-{date:yyyyMMdd}@habitinator",
            "To-do",
            todo.Title,
            todo.Notes,
            todo.Tags);

    /// <summary>Escapes a TEXT value per RFC 5545. Backslash first so the other escapes are not doubled.</summary>
    private static string EscapeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            switch (c)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case ';':
                    builder.Append("\\;");
                    break;
                case ',':
                    builder.Append("\\,");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append(c);
                    break;
                default:
                    if (c >= ' ')
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    ///     Writes one content line. Lines longer than 75 UTF-8 bytes are folded onto continuation
    ///     lines that start with a space, so a long title or a non-ASCII title stays valid.
    /// </summary>
    private static void AppendLine(StringBuilder builder, string line)
    {
        var current = new StringBuilder(line.Length);
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (bytes + runeBytes > 75)
            {
                builder.Append(current).Append("\r\n ");
                current.Clear();
                bytes = 1;
            }

            current.Append(rune);
            bytes += runeBytes;
        }

        builder.Append(current).Append("\r\n");
    }

    private sealed record CalendarEntry(
        DateOnly Date,
        int SectionOrder,
        string Uid,
        string Section,
        string Title,
        string? Notes,
        string? Tags);
}
