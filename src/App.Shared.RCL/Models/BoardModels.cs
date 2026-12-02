using System.Text.Json;
using System.Text.Json.Serialization;

using App.Shared.RCL.Services;

namespace App.Shared.RCL.Models;

public enum BoardSection
{
    Habit,
    Daily,
    Todo
}

public enum HabitResetPeriod
{
    Daily,
    Weekly,
    Monthly
}

/// <summary>How often a daily, or its checklist due logic, is scheduled to repeat.</summary>
public enum DailyRepeatType
{
    Daily,
    Weekly,
    Monthly,
    Yearly
}

/// <summary>
///     How often a to-do comes back after it is completed. Unlike a daily, a to-do has one open
///     occurrence at a time, so the rule describes the gap between occurrences.
/// </summary>
public enum TodoRepeatType
{
    None,
    Daily,
    Weekly,
    Monthly,
    Yearly
}

/// <param name="DoneOn">
///     Local day the subtask was checked. The check stays current for the rest of the daily's
///     repeat cycle. Rows written before this field existed have no day, so the next cycle
///     rollover clears their checks.
/// </param>
public sealed record DailyChecklistItem(
    Guid Id,
    string Text,
    bool IsDone = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateOnly? DoneOn = null);

/// <param name="Truncated">
///     True when the server capped the snapshot at its maximum row count. Clients must keep
///     their existing mirror and pull the rest through the sync delta instead of replacing it.
/// </param>
public sealed record BoardSnapshot(
    IReadOnlyList<HabitItem> Habits,
    IReadOnlyList<DailyItem> Dailies,
    IReadOnlyList<TodoItem> Todos,
    int ProtocolVersion = BoardProtocolVersion.Current,
    bool Truncated = false);

public static class BoardTagUtil
{
    public const int MaxTagsLength = 500;

    public static IEnumerable<string> ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield break;
        }

        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0)
            {
                yield return part;
            }
        }
    }

    public static string? Canonicalize(string? raw)
    {
        if (raw is null)
        {
            return null;
        }

        return string.Join(",", ParseTags(raw));
    }

    public static void EnsureLength(string? canonicalTags, string field = "tags")
    {
        if (canonicalTags is not null && canonicalTags.Length > MaxTagsLength)
        {
            throw new ArgumentException($"{field}: expected at most {MaxTagsLength} chars, got {canonicalTags.Length} chars.", field);
        }
    }

    /// <summary>
    ///     Adds tags in order. Comparison is case-insensitive, so "Work" does not add a second
    ///     "work", and the first spelling already on the item stays. Blank tags and tags with a
    ///     comma are skipped because the column stores one comma-separated list.
    /// </summary>
    public static string? Add(string? raw, IEnumerable<string> additions)
    {
        ArgumentNullException.ThrowIfNull(additions);
        var tags = ParseTags(raw).ToList();
        foreach (var addition in additions)
        {
            var tag = addition.Trim();
            if (tag.Length == 0 || tag.Contains(',', StringComparison.Ordinal))
            {
                continue;
            }

            if (!tags.Any(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase)))
            {
                tags.Add(tag);
            }
        }

        return tags.Count == 0 ? null : string.Join(",", tags);
    }

    /// <summary>Removes whole tags, case-insensitively. A partial name never removes a tag.</summary>
    public static string? Remove(string? raw, IEnumerable<string> removals)
    {
        ArgumentNullException.ThrowIfNull(removals);
        var drop = removals
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tags = ParseTags(raw).Where(tag => !drop.Contains(tag)).ToList();
        return tags.Count == 0 ? null : string.Join(",", tags);
    }
}

public static class DailyChecklistJson
{
    public static IReadOnlyList<DailyChecklistItem> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var rows = SharedJson.Deserialize<DailyChecklistItem[]>(json);
            return rows?.Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string? Serialize(IReadOnlyList<DailyChecklistItem> items)
    {
        var cleaned = items
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .Select(x => new DailyChecklistItem(
                x.Id == Guid.Empty ? Guid.NewGuid() : x.Id,
                ZalgoSanitizer.SanitizeAndTrim(x.Text),
                x.IsDone,
                x.IsDone ? x.DoneOn : null))
            .ToList();
        if (cleaned.Count == 0)
        {
            return null;
        }

        return SharedJson.Serialize(cleaned);
    }

    public static string? Normalize(string? json) => Serialize(Parse(json));

    /// <summary>
    ///     Clears subtask checks that belong to an earlier repeat cycle. A weekly daily keeps its
    ///     subtask checks through the off days, then resets them on the next scheduled day.
    ///     Unchecked rows and checks made in the current cycle stay as they are. Returns the
    ///     input unchanged when nothing is stale.
    /// </summary>
    public static string? ResetDoneForCycle(string? json, DailyItem daily, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(daily);
        var rows = Parse(json);
        if (rows.Count == 0)
        {
            return Normalize(json);
        }

        // Any check made today belongs to the current cycle, whatever the schedule.
        if (!rows.Any(x => x.IsDone && x.DoneOn != today))
        {
            return json;
        }

        var cycleStart = DailySchedule.CurrentCycleStart(daily, today);
        var stale = false;
        var adjusted = new List<DailyChecklistItem>(rows.Count);
        foreach (var row in rows)
        {
            if (row.IsDone && !IsInCurrentCycle(row.DoneOn, cycleStart, today))
            {
                adjusted.Add(row with { IsDone = false, DoneOn = null });
                stale = true;
            }
            else
            {
                adjusted.Add(row);
            }
        }

        return stale ? Serialize(adjusted) : json;
    }

    private static bool IsInCurrentCycle(DateOnly? doneOn, DateOnly? cycleStart, DateOnly today)
    {
        if (doneOn is not { } day || day > today)
        {
            return false;
        }

        return cycleStart is { } start ? day >= start : day == today;
    }

    /// <summary>
    ///     Sets <c>DoneOn</c> to <paramref name="today" /> on checked rows that have no day. Call
    ///     this for a daily when a write supplies <c>isDone</c> without <c>doneOn</c>. A check
    ///     made now belongs to today's cycle.
    /// </summary>
    public static string? StampUndatedDone(string? json, DateOnly today)
    {
        var rows = Parse(json);
        if (rows.Count == 0)
        {
            return Normalize(json);
        }

        var adjusted = rows
            .Select(x => x.IsDone && x.DoneOn is null ? x with { DoneOn = today } : x)
            .ToList();
        return Serialize(adjusted);
    }
}
