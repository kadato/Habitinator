using System.Text.Json;
using System.Text.Json.Serialization;

namespace App.Shared.RCL.Models;

/// <summary>
///     Shared board item fields. A concrete item is a <see cref="HabitItem" />, a
///     <see cref="DailyItem" />, or a <see cref="TodoItem" />, so fields that belong to one section
///     cannot be set on another. The wire shape stays flat: each item serializes its own fields plus
///     the <see cref="Section" /> discriminator.
/// </summary>
[JsonConverter(typeof(BoardItemJsonConverter))]
public abstract record BoardItem
{
    public required Guid Id { get; init; }

    public required string Title { get; init; }

    public string? Notes { get; init; }

    public string? Tags { get; init; }

    /// <summary>Optional cue or trigger for habits and routines (e.g. "After morning coffee").</summary>
    public string? Cue { get; init; }

    /// <summary>Optional 2-minute minimum version for low-energy days.</summary>
    public string? MinimumVersion { get; init; }

    /// <summary>
    ///     Urgency of the item. <see cref="BoardPriority.None" /> is the default, so items written
    ///     before priorities existed stay unprioritized. Survives a section move.
    /// </summary>
    public BoardPriority Priority { get; init; }

    /// <summary>Subtask list for dailies and to-dos, and the optional habit checklist.</summary>
    public string? ChecklistJson { get; init; }

    /// <summary>True if the item is archived and hidden from the active board.</summary>
    public bool IsArchived { get; init; }

    /// <summary>Explicit user-defined sort position. New items get max+1. Reorder sets midpoint between neighbours.</summary>
    public double? SortOrder { get; init; }

    /// <summary>Server row version for optimistic concurrency and incremental sync. Maps to <c>UpdatedAtUtc</c> on the server.</summary>
    public DateTimeOffset? ServerUpdatedAtUtc { get; init; }

    /// <summary>Server creation time for display and audit only. Do not use for ordering.</summary>
    public DateTimeOffset? CreatedAtUtc { get; init; }

    /// <summary>The section this item belongs to. Also written to the wire as the item's discriminator.</summary>
    public abstract BoardSection Section { get; }
}

/// <param name="Counter">The + counter when <see cref="TrackPlus" /> is enabled.</param>
/// <param name="NegativeCounter">Tally for the minus button when <see cref="TrackMinus" /> is enabled.</param>
public sealed record HabitItem : BoardItem
{
    public override BoardSection Section => BoardSection.Habit;

    public int Counter { get; init; }

    public int NegativeCounter { get; init; }

    public bool TrackPlus { get; init; } = true;

    public bool TrackMinus { get; init; } = true;

    public HabitResetPeriod ResetPeriod { get; init; } = HabitResetPeriod.Daily;

    /// <summary>Local-day start of the period the habit counters belong to. Null for rows written before resets existed.</summary>
    public DateOnly? HabitPeriodStart { get; init; }

    /// <summary>
    ///     Optional habit goal for the current reset period. Null or zero means the habit has no goal.
    ///     The plus counter is measured against this target.
    /// </summary>
    public int? TargetCount { get; init; }

    /// <summary>
    ///     Weekday mask for the days the habit is due, see <see cref="HabitSchedule" />.
    ///     Zero means every day, the behavior of habits written before schedules existed.
    /// </summary>
    public int HabitWeekdays { get; init; }
}

/// <param name="Counter">
///     The larger of the event-derived streak and the stored <c>Counter</c> column, representing the last
///     value from the daily edit dialog and backfill, so a manual change is visible in the API/UI even
///     when the computed streak lags.
/// </param>
public sealed record DailyItem : BoardItem
{
    public override BoardSection Section => BoardSection.Daily;

    public bool IsCompleted { get; init; }

    public int Counter { get; init; }

    /// <summary>Start date for scheduling. Null means unset.</summary>
    public DateOnly? DailyStartDate { get; init; }

    public DailyRepeatType DailyRepeat { get; init; } = DailyRepeatType.Daily;

    public int DailyRepeatInterval { get; init; } = 1;

    /// <summary>
    ///     Weekly weekday mask, see <see cref="DailyWeekdays" />. Zero means no mask, the legacy
    ///     behavior of repeating on the start date's weekday. Only honored when
    ///     <see cref="DailyRepeat" /> is <see cref="DailyRepeatType.Weekly" />.
    /// </summary>
    public int DailyWeekdays { get; init; }

    /// <summary>UTC calendar day the daily was last checked off. Null = not completed for this cycle.</summary>
    public DateOnly? DailyLastCompletedOn { get; init; }

    /// <summary>
    ///     The day a postponed daily occurrence now falls on. The occurrence is not due on the
    ///     days it was moved from, and it is due on this day even when the repeat schedule would
    ///     not place it here. The repeat schedule is unchanged.
    /// </summary>
    public DateOnly? DailyPostponedUntil { get; init; }

    /// <summary>
    ///     The first day the postponed occurrence was moved from. Null means the only moved day
    ///     is the day before <see cref="DailyPostponedUntil" />.
    /// </summary>
    public DateOnly? DailyPostponedFrom { get; init; }

    /// <summary>
    ///     The local day this occurrence was skipped. A matching day is not due, but the
    ///     day still bridges the streak without adding to it.
    /// </summary>
    public DateOnly? DailySkippedOn { get; init; }
}

public sealed record TodoItem : BoardItem
{
    public override BoardSection Section => BoardSection.Todo;

    public bool IsCompleted { get; init; }

    /// <summary>Due date for to-dos. Stored in the same DB column as the daily start date.</summary>
    public DateOnly? TodoDueDate { get; init; }

    /// <summary>True when <see cref="TodoDueDate" /> is a hard external deadline rather than a flexible planned date.</summary>
    public bool IsHardDeadline { get; init; }

    /// <summary>
    ///     Repeat rule for a recurring to-do. <see cref="TodoRepeatType.None" /> means a one-off.
    ///     See <see cref="TodoRepeatSchedule" /> for the next-occurrence rules.
    /// </summary>
    public TodoRepeatType TodoRepeat { get; init; }

    /// <summary>Number of repeat periods between occurrences, 1 to 999.</summary>
    public int TodoRepeatInterval { get; init; } = 1;

    /// <summary>
    ///     Day of the month a monthly or yearly series is anchored to, 1 to 31. It keeps the
    ///     intended day across shorter months, so Jan 31 becomes Feb 28 and then Mar 31.
    ///     Null means the current due date's day.
    /// </summary>
    public int? TodoRepeatAnchorDay { get; init; }

    /// <summary>Last day a repeating to-do may come back. Null means it repeats without an end.</summary>
    public DateOnly? TodoRepeatEndDate { get; init; }

    /// <summary>
    ///     Local day the current occurrence was completed. Anchors the next occurrence, so a
    ///     to-do completed late does not reopen on a day that is already past.
    /// </summary>
    public DateOnly? TodoLastCompletedOn { get; init; }
}
